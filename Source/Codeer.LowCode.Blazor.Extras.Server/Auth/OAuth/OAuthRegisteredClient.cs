using Codeer.LowCode.Blazor.Extras.Server.Jobs;
using Codeer.LowCode.Blazor.Extras.Server.Properties;
using Microsoft.IdentityModel.Tokens;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Codeer.LowCode.Blazor.Extras.Server.Auth.OAuth
{
    /// <summary>
    /// 前もって登録したクライアント。設定に書いたもの (起動時に確かめ、鍵を読んでおく。誤りは例外で知らせる) と、
    /// 画面で発行したキー (要求のたびに <see cref="ApiAccessStore"/> の行から作る)。
    /// </summary>
    internal sealed class OAuthRegisteredClient
    {
        const int MinSecretLength = 32;
        const int MinRsaKeySize = 2048;

        public OAuthClient Client { get; }
        /// <summary>認めている範囲。設定に書いたものは全部の口で Scopes、キーはその人の許可。</summary>
        public OAuthGrant Grant { get; }
        public string ServiceAccount { get; }
        /// <summary>キーの持ち主のユーザー Id。設定に書いたものは null (ServiceAccount が名前で指す)。</summary>
        public string? UserId { get; }
        /// <summary>キーの、秘密と持ち主の指紋。秘密を作り直すと変わる (発行済みのトークンを断る)。</summary>
        public string? Stamp { get; }
        /// <summary>人がログインせずにトークンを取れるか (client_credentials)。</summary>
        public bool ActsAsUser => UserId != null || ServiceAccount.Length != 0;
        public IReadOnlyList<SecurityKey> Keys { get; }
        public bool HasSecrets => _secretHashes.Length != 0;

        //秘密は長さによらず同じ時間で比べるため、ハッシュで持つ
        readonly byte[][] _secretHashes;

        OAuthRegisteredClient(OAuthClientSettings settings, IReadOnlyList<SecurityKey> keys)
        {
            Client = new OAuthClient(settings.ClientId, settings.Name, [.. settings.RedirectUris], this);
            Grant = OAuthGrant.OfScopes(settings.Scopes);
            ServiceAccount = settings.ServiceAccount;
            Keys = keys;
            _secretHashes = settings.Secrets.Select(Hash).ToArray();
        }

        /// <summary>画面で発行したキー。戻り先を持たないので、人がログインして許可する流れには使えない。</summary>
        internal OAuthRegisteredClient(ApiAccess access, byte[] secretHash)
        {
            Client = new OAuthClient(access.ClientId, string.Empty, [], this);
            Grant = OAuthGrant.Of(access);
            ServiceAccount = string.Empty;
            UserId = access.UserId;
            Stamp = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Convert.ToHexString(secretHash).ToLowerInvariant() + "\n" + access.UserId)));
            Keys = [];
            _secretHashes = [secretHash];
        }

        static byte[] Hash(string secret) => SHA256.HashData(Encoding.UTF8.GetBytes(secret));

        /// <summary>秘密が登録したもののどれかと同じか。どれと比べても、合っても合わなくても同じ時間をかける。</summary>
        public bool IsValidSecret(string secret)
        {
            var hash = Hash(secret);
            var valid = false;
            foreach (var registered in _secretHashes) valid |= CryptographicOperations.FixedTimeEquals(registered, hash);
            return valid;
        }

        public static IReadOnlyDictionary<string, OAuthRegisteredClient> Create(IReadOnlyList<OAuthClientSettings> clients, IReadOnlyList<ServiceAccount> serviceAccounts)
        {
            var result = new Dictionary<string, OAuthRegisteredClient>(StringComparer.Ordinal);
            for (var i = 0; i < clients.Count; i++)
            {
                var settings = clients[i];
                var index = i + 1;
                InvalidOperationException Error(string reason) => new(string.Format(Resources.OAuth_ClientSettingError, index, settings.ClientId, reason));

                if (settings.ClientId.Length == 0 || settings.ClientId.Any(c => c is <= ' ' or > '~' or ':')) throw Error(Resources.OAuth_ClientSettingClientId);
                if (result.ContainsKey(settings.ClientId)) throw Error(Resources.OAuth_ClientSettingDuplicated);
                if (settings.Scopes.Length == 0 || settings.Scopes.Any(string.IsNullOrWhiteSpace)) throw Error(Resources.OAuth_ClientSettingScopes);
                if (settings.ServiceAccount.Length == 0 && settings.RedirectUris.Length == 0) throw Error(Resources.OAuth_ClientSettingNoGrant);
                if (settings.ServiceAccount.Length != 0 && string.IsNullOrEmpty(Jobs.ServiceAccount.FindLoginName(serviceAccounts, settings.ServiceAccount)))
                    throw Error(string.Format(Resources.OAuth_ClientSettingServiceAccount, settings.ServiceAccount));
                for (var n = 0; n < settings.RedirectUris.Length; n++)
                {
                    if (!IsValidRedirectUri(settings.RedirectUris[n])) throw Error(string.Format(Resources.OAuth_ClientSettingRedirectUri, n + 1));
                }
                if (settings.PublicKeys.Length == 0 && settings.Secrets.Length == 0) throw Error(Resources.OAuth_ClientSettingNoCredential);
                for (var n = 0; n < settings.Secrets.Length; n++)
                {
                    if (settings.Secrets[n] == null || settings.Secrets[n].Length < MinSecretLength) throw Error(string.Format(Resources.OAuth_ClientSettingSecret, n + 1, MinSecretLength));
                }
                var keys = new List<SecurityKey>();
                for (var n = 0; n < settings.PublicKeys.Length; n++)
                {
                    var pem = settings.PublicKeys[n] ?? string.Empty;
                    if (pem.Contains("PRIVATE KEY-----", StringComparison.Ordinal)) throw Error(string.Format(Resources.OAuth_ClientSettingPrivateKey, n + 1));
                    keys.Add(ReadPublicKey(pem) ?? throw Error(string.Format(Resources.OAuth_ClientSettingPublicKey, n + 1)));
                }
                result.Add(settings.ClientId, new OAuthRegisteredClient(settings, keys));
            }
            return result;
        }

        static bool IsValidRedirectUri(string uri)
            => OAuthClient.IsLoopback(uri, out var parsed)
               || (parsed != null && parsed.Scheme == Uri.UriSchemeHttps && string.IsNullOrEmpty(parsed.UserInfo) && string.IsNullOrEmpty(parsed.Fragment));

        //公開鍵 (SPKI / RSA PUBLIC KEY) か証明書の PEM。読めない・弱い鍵は null
        static SecurityKey? ReadPublicKey(string pem)
        {
            if (pem.Contains("BEGIN CERTIFICATE-----", StringComparison.Ordinal))
            {
                try
                {
                    using var certificate = X509Certificate2.CreateFromPem(pem);
                    using var rsa = certificate.GetRSAPublicKey();
                    if (rsa != null) return ToKey(rsa);
                    using var ecdsa = certificate.GetECDsaPublicKey();
                    return ecdsa == null ? null : ToKey(ecdsa);
                }
                catch (CryptographicException)
                {
                    return null;
                }
            }
            using (var rsa = RSA.Create())
            {
                if (TryImport(rsa, pem)) return ToKey(rsa);
            }
            using (var ecdsa = ECDsa.Create())
            {
                return TryImport(ecdsa, pem) ? ToKey(ecdsa) : null;
            }
        }

        static bool TryImport(AsymmetricAlgorithm algorithm, string pem)
        {
            try
            {
                algorithm.ImportFromPem(pem);
                return true;
            }
            catch (Exception e) when (e is ArgumentException or CryptographicException)
            {
                return false;
            }
        }

        //検証のたびに鍵を作れる形 (値) で持つ。AsymmetricAlgorithm の実体は複数の要求で同時に使えない
        static SecurityKey? ToKey(RSA rsa)
            => rsa.KeySize < MinRsaKeySize ? null : new RsaSecurityKey(rsa.ExportParameters(false));

        static SecurityKey? ToKey(ECDsa ecdsa)
        {
            var parameters = ecdsa.ExportParameters(false);
            var curve = parameters.Curve.Oid.Value switch
            {
                "1.2.840.10045.3.1.7" => JsonWebKeyECTypes.P256,
                "1.3.132.0.34" => JsonWebKeyECTypes.P384,
                "1.3.132.0.35" => JsonWebKeyECTypes.P521,
                _ => parameters.Curve.Oid.FriendlyName switch
                {
                    "nistP256" or "ECDSA_P256" => JsonWebKeyECTypes.P256,
                    "nistP384" or "ECDSA_P384" => JsonWebKeyECTypes.P384,
                    "nistP521" or "ECDSA_P521" => JsonWebKeyECTypes.P521,
                    _ => null,
                },
            };
            return curve == null ? null : new JsonWebKey
            {
                Kty = JsonWebAlgorithmsKeyTypes.EllipticCurve,
                Crv = curve,
                X = Base64UrlEncoder.Encode(parameters.Q.X),
                Y = Base64UrlEncoder.Encode(parameters.Q.Y),
            };
        }
    }
}
