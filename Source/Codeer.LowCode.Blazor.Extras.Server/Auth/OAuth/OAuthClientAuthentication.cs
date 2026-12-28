using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using OpenIddict.Abstractions;
using OpenIddict.Server;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace Codeer.LowCode.Blazor.Extras.Server.Auth.OAuth
{
    /// <summary>
    /// トークンの口・失効の口に来たクライアントの認証。クライアントを保存しない OpenIddict (degraded mode) は、クライアントの有無も秘密も見ず、
    /// 証明の JWT (client_assertion) は鍵が無いので必ず断る。その検査の前に、ここで全部を見る。
    /// </summary>
    internal static class OAuthClientAuthentication
    {
        const int MaxAssertionLength = 16 * 1024;
        static readonly TimeSpan MaxAssertionLifetime = TimeSpan.FromMinutes(10);
        static readonly TimeSpan ClockSkew = TimeSpan.FromMinutes(1);

        /// <summary>証明の JWT で受ける署名の方式。対称鍵 (HS*) と署名なし (none) は受けない。</summary>
        public static readonly string[] SigningAlgorithms =
        [
            SecurityAlgorithms.RsaSha256, SecurityAlgorithms.RsaSha384, SecurityAlgorithms.RsaSha512,
            SecurityAlgorithms.RsaSsaPssSha256, SecurityAlgorithms.RsaSsaPssSha384, SecurityAlgorithms.RsaSsaPssSha512,
            SecurityAlgorithms.EcdsaSha256, SecurityAlgorithms.EcdsaSha384, SecurityAlgorithms.EcdsaSha512,
        ];

        public static async ValueTask HandleAsync(OpenIddictServerEvents.ProcessAuthenticationContext context, OAuthServerState state)
        {
            if (context.EndpointType is not (OpenIddictServerEndpointType.Token or OpenIddictServerEndpointType.Revocation)) return;
            context.ValidateClientAssertion = false;

            var http = OAuthServer.Http(context.Transaction);
            var request = context.Request;
            var assertion = request.ClientAssertion;
            var clientId = string.IsNullOrEmpty(request.ClientId) && !string.IsNullOrEmpty(assertion) ? ReadIssuer(assertion) : request.ClientId;
            var client = await state.FindClientAsync(http, clientId);
            if (client == null)
            {
                context.Reject(Errors.InvalidClient, "The client is not registered.");
                return;
            }

            if (client.Registered is not { } registered)
            {
                //自分で登録したクライアントは秘密を持たない
                if (!string.IsNullOrEmpty(assertion) || !string.IsNullOrEmpty(request.ClientSecret))
                {
                    context.Reject(Errors.InvalidClient, "The client is a public client and cannot use client credentials.");
                    return;
                }
            }
            else
            {
                var failure = !string.IsNullOrEmpty(assertion) ? await ValidateAssertionAsync(http, state, context.BaseUri, client, registered, assertion)
                    : string.IsNullOrEmpty(request.ClientSecret) ? "no client credentials"
                    : registered.IsValidSecret(request.ClientSecret) ? null : "wrong client secret";
                if (failure != null)
                {
                    //理由はログだけに書く (クライアントには認証の失敗としか言わない)。秘密・JWT は書かない
                    context.Logger.LogWarning("OAuth client authentication failed. ClientId: {ClientId}, Reason: {Reason}", client.ClientId, failure);
                    context.Reject(Errors.InvalidClient, "The client credentials are not valid.");
                    return;
                }
            }
            request.ClientId = client.ClientId;
            OAuthServer.SetAuthenticatedClient(context.Transaction, client);
            if (context.EndpointType != OpenIddictServerEndpointType.Token) return;

            if (request.IsClientCredentialsGrantType())
            {
                if (!client.IsServiceAccountAllowed()) context.Reject(Errors.UnauthorizedClient, "The client cannot use the client_credentials grant.");
            }
            else if (!state.IsSignInAllowed(client))
            {
                context.Reject(Errors.UnauthorizedClient, "The client cannot use this grant.");
            }
        }

        static bool IsServiceAccountAllowed(this OAuthClient client) => client.Registered?.ActsAsUser == true;

        static JsonWebToken? Read(string assertion)
        {
            if (assertion.Length > MaxAssertionLength) return null;
            try
            {
                return new JsonWebToken(assertion);
            }
            catch (Exception)
            {
                return null;
            }
        }

        //client_id の無い要求がどのクライアントのものか。ここではまだ信用しない (下で鍵を選ぶためだけ)
        static string? ReadIssuer(string assertion)
        {
            try
            {
                return Read(assertion)?.Issuer;
            }
            catch (Exception)
            {
                return null;
            }
        }

        //クライアントの証明の JWT (RFC 7523)。通れば null、通らなければログに書く理由
        static async Task<string?> ValidateAssertionAsync(HttpContext http, OAuthServerState state, Uri? baseUri, OAuthClient client, OAuthRegisteredClient registered, string assertion)
        {
            if (registered.Keys.Count == 0) return "no public key is registered";
            var token = Read(assertion);
            if (token == null || token.IsEncrypted) return "unreadable assertion";
            if (token.TryGetHeaderValue<object>("crit", out _)) return "unsupported critical header";
            if (!IsClientAssertionType(token.Typ)) return "unexpected typ";

            //署名は、このクライアントの鍵のどれかで通ること (kid は手がかりに過ぎないので、合わなくても全部の鍵で試す)
            var result = await new JsonWebTokenHandler().ValidateTokenAsync(token, new TokenValidationParameters
            {
                IssuerSigningKeys = registered.Keys,
                TryAllIssuerSigningKeys = true,
                ValidAlgorithms = SigningAlgorithms,
                RequireSignedTokens = true,
                //発行者・宛先・期限は下で見る
                ValidateIssuer = false,
                ValidateAudience = false,
                ValidateLifetime = false,
            });
            if (!result.IsValid) return "invalid signature (" + result.Exception?.GetType().Name + ")";

            if (!string.Equals(token.Issuer, client.ClientId, StringComparison.Ordinal) || !string.Equals(token.Subject, client.ClientId, StringComparison.Ordinal))
                return "iss and sub must be the client id";
            //宛先はこの認可サーバーだけ (ほかのサーバーと並べた証明は、そのサーバーがこちらで使える)
            var audiences = token.Audiences.ToList();
            if (baseUri == null || audiences.Count != 1 || !GetAudiences(http, baseUri).Contains(audiences[0], StringComparer.Ordinal)) return "aud must be the issuer or the token endpoint";

            var now = state.GetUtcNow(http);
            if (token.ValidTo == DateTime.MinValue) return "no exp";
            var expires = new DateTimeOffset(DateTime.SpecifyKind(token.ValidTo, DateTimeKind.Utc));
            if (expires + ClockSkew <= now) return "expired";
            if (expires > now + MaxAssertionLifetime + ClockSkew) return "exp is too far in the future";
            if (token.ValidFrom != DateTime.MinValue && new DateTimeOffset(DateTime.SpecifyKind(token.ValidFrom, DateTimeKind.Utc)) > now + ClockSkew) return "not yet valid";
            if (string.IsNullOrEmpty(token.Id)) return "no jti";

            //1 つの証明は 1 回だけ (期限が切れるまで覚える)
            return await OAuthTokenStore.TryUseOnceAsync(http, "assertion", client.ClientId + "\n" + token.Id, expires - now + ClockSkew) ? null : "jti has already been used";
        }

        //typ は無しか JWT か、証明専用の型 (RFC 7523bis)。ほかの用途の JWT は受けない
        static bool IsClientAssertionType(string? typ)
        {
            const string prefix = "application/";
            if (typ != null && typ.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) typ = typ[prefix.Length..];
            return string.IsNullOrEmpty(typ) || typ.Equals("JWT", StringComparison.OrdinalIgnoreCase) || typ.Equals("client-authentication+jwt", StringComparison.OrdinalIgnoreCase);
        }

        //発行者の URL (末尾の / は有っても無くてもよい) とトークンの口の URL
        static string[] GetAudiences(HttpContext http, Uri issuer)
            => [issuer.AbsoluteUri.TrimEnd('/'), issuer.AbsoluteUri.TrimEnd('/') + "/", OAuthServer.AppUrl(http.Request, OAuthServer.TokenPath)];
    }
}
