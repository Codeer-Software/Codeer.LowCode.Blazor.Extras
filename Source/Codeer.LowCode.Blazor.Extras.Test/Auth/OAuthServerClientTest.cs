using Codeer.LowCode.Blazor.Extras.Server.Auth.OAuth;
using Codeer.LowCode.Blazor.Extras.Server.Jobs;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Codeer.LowCode.Blazor.Extras.Test.Auth
{
    /// <summary>前もって登録したクライアント: 認証の方法・client_credentials・秘密を持つ Web アプリの認可コード・設定から消したとき。</summary>
    public class OAuthServerClientTest : OAuthServerTestBase
    {
        const string SecretOld = "old-0123456789abcdef0123456789abcdef";
        const string SecretNew = "new-0123456789abcdef0123456789abcdef";
        const string WebCallback = "https://web.test/signin";

        RSA _rsa = null!;
        RSA _rsaOld = null!;
        RSA _rsaOther = null!;
        ECDsa _ecdsa = null!;

        [OneTimeSetUp]
        public void CreateKeys()
        {
            _rsa = RSA.Create(2048);
            _rsaOld = RSA.Create(2048);
            _rsaOther = RSA.Create(2048);
            _ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        }

        [OneTimeTearDown]
        public void DisposeKeys()
        {
            _rsa.Dispose();
            _rsaOld.Dispose();
            _rsaOther.Dispose();
            _ecdsa.Dispose();
        }

        protected override ServiceAccount[] CreateServiceAccounts() => [new() { Name = "batch", User = "batch" }, new() { Name = "missing", User = "nobody" }];

        OAuthClientSettings KeyClient => new() { ClientId = "key-client", Scopes = ["data.read", "data.write"], ServiceAccount = "batch", PublicKeys = [_rsaOld.ExportSubjectPublicKeyInfoPem(), _rsa.ExportSubjectPublicKeyInfoPem(), _ecdsa.ExportSubjectPublicKeyInfoPem()] };
        OAuthClientSettings OtherKeyClient => new() { ClientId = "other-key-client", Scopes = ["data.read"], ServiceAccount = "batch", PublicKeys = [_rsaOther.ExportSubjectPublicKeyInfoPem()] };
        static OAuthClientSettings SecretClient => new() { ClientId = "secret-client", Name = "Batch", Scopes = ["data.read"], ServiceAccount = "BATCH", Secrets = [SecretOld, SecretNew] };
        static OAuthClientSettings MissingUserClient => new() { ClientId = "missing-user", Scopes = ["data.read"], ServiceAccount = "missing", Secrets = [SecretNew] };
        static OAuthClientSettings WebClient => new() { ClientId = "web", Name = "Web App", Scopes = ["data.read"], RedirectUris = [WebCallback], Secrets = [SecretNew] };

        static OAuthServerSettings Settings(params OAuthClientSettings[] clients) => new() { RedirectUris = [Callback], Clients = clients };
        protected override OAuthServerSettings CreateSettings() => Settings(KeyClient, OtherKeyClient, SecretClient, MissingUserClient, WebClient);

        string Assertion(SecurityKey key, string algorithm = SecurityAlgorithms.RsaSha256, string clientId = "key-client", string? sub = null, object? aud = null, string? jti = null, bool noJti = false,
            TimeSpan? lifetime = null, bool noExpiration = false, string? typ = null)
        {
            var claims = new Dictionary<string, object> { ["iss"] = clientId, ["sub"] = sub ?? clientId, ["aud"] = aud ?? "https://localhost/" };
            if (!noJti) claims["jti"] = jti ?? Guid.NewGuid().ToString("N");
            if (!noExpiration) claims["exp"] = _time.GetUtcNow().Add(lifetime ?? TimeSpan.FromMinutes(5)).ToUnixTimeSeconds();
            return new JsonWebTokenHandler { SetDefaultTimesOnTokenCreation = false }.CreateToken(new SecurityTokenDescriptor
            {
                Claims = claims, TokenType = typ ?? "JWT", SigningCredentials = new SigningCredentials(key, algorithm),
            });
        }

        string RsaAssertion(string clientId = "key-client") => Assertion(new RsaSecurityKey(_rsa), clientId: clientId);

        Task<HttpResponseMessage> AssertionTokenAsync(string assertion, string? clientId = null, string? scope = null)
        {
            var form = new Dictionary<string, string>
            {
                ["grant_type"] = "client_credentials", ["client_assertion_type"] = "urn:ietf:params:oauth:client-assertion-type:jwt-bearer", ["client_assertion"] = assertion,
            };
            if (clientId != null) form["client_id"] = clientId;
            if (scope != null) form["scope"] = scope;
            return TokenAsync(form);
        }

        Task<HttpResponseMessage> SecretTokenAsync(string clientId, string secret, string? scope = null, string? resource = null)
        {
            var form = new Dictionary<string, string> { ["grant_type"] = "client_credentials", ["client_id"] = clientId, ["client_secret"] = secret };
            if (scope != null) form["scope"] = scope;
            if (resource != null) form["resource"] = resource;
            return TokenAsync(form);
        }

        static async Task<string> AccessTokenAsync(HttpResponseMessage response)
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
            return (await JsonAsync(response)).GetProperty("access_token").GetString()!;
        }

        [Test]
        public async Task client_credentialsはどの認証方法でもサービスアカウントのユーザーで動きリフレッシュトークンを出さない()
        {
            await WithUserTableAsync(async db =>
            {
                foreach (var response in new[]
                {
                    await AssertionTokenAsync(RsaAssertion()),
                    await TokenAsync(new() { ["grant_type"] = "client_credentials" }, basic: "secret-client:" + SecretNew),
                    await SecretTokenAsync("secret-client", SecretNew),
                })
                {
                    var token = await JsonAsync(response);
                    Assert.That(token.TryGetProperty("refresh_token", out _), Is.False);
                    var called = await SendAsync(HttpMethod.Get, "mcp", bearer: token.GetProperty("access_token").GetString());
                    Assert.That(called.StatusCode, Is.EqualTo(HttpStatusCode.OK));
                    //ログインしたことの無いユーザー (印が空) でも、印を採番して照合できる
                    var user = (await called.Content.ReadAsStringAsync()).Split('|');
                    Assert.That(user[0], Is.EqualTo("2"));
                    Assert.That(user[2], Is.Not.Empty);
                    Assert.That(user[3], Is.AnyOf("key-client", "secret-client"));
                }
            });
        }

        [Test]
        public async Task サービスアカウントのユーザーが停止中か見つからなければ断り停止した時点でトークンも使えない()
        {
            await WithUserTableAsync(async db =>
            {
                var token = await AccessTokenAsync(await SecretTokenAsync("secret-client", SecretNew));
                Assert.That(await CallAsync(token), Is.EqualTo(HttpStatusCode.OK));
                await AssertErrorAsync(await SecretTokenAsync("missing-user", SecretNew), "invalid_grant");

                await db.ExecuteAsync("Main", "UPDATE app_users SET is_active = 0 WHERE id = 2", new());
                Assert.That(await CallAsync(token), Is.EqualTo(HttpStatusCode.Unauthorized));
                await AssertErrorAsync(await SecretTokenAsync("secret-client", SecretNew), "invalid_grant");
            });
        }

        [Test]
        public async Task 契約の無いアプリではServiceAccountsのUserをユーザーのIdとして使う()
        {
            var token = await AccessTokenAsync(await SecretTokenAsync("secret-client", SecretNew));
            Assert.That(await (await SendAsync(HttpMethod.Get, "mcp", bearer: token)).Content.ReadAsStringAsync(), Is.EqualTo("batch|batch||secret-client"));
        }

        [Test]
        public async Task クライアントの上限のスコープまでしか出さない()
        {
            var token = await JsonAsync(await SecretTokenAsync("secret-client", SecretNew, scope: "data.read data.write"));
            Assert.That(token.GetProperty("scope").GetString(), Is.EqualTo("data.read"));
            await AssertErrorAsync(await SecretTokenAsync("secret-client", SecretNew, scope: "data.write"), "invalid_scope");
            await AssertErrorAsync(await SecretTokenAsync("secret-client", SecretNew, resource: "https://localhost/unknown"), "invalid_target");
            var api = await AccessTokenAsync(await SecretTokenAsync("secret-client", SecretNew, resource: "https://localhost/api/v1"));
            Assert.That(await CallAsync(api), Is.EqualTo(HttpStatusCode.Unauthorized));

            //上限を狭めると、発行済みのトークンでもその時点から効かない
            var write = await AccessTokenAsync(await AssertionTokenAsync(RsaAssertion()));
            Assert.That(await CallAsync(write, "api/v1/records", HttpMethod.Post), Is.EqualTo(HttpStatusCode.OK));
            var narrowed = KeyClient;
            narrowed.Scopes = ["data.read"];
            await RestartAsync(Settings(narrowed));
            Assert.That(await CallAsync(write, "api/v1/records", HttpMethod.Post), Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(await CallAsync(write, "api/v1/records"), Is.EqualTo(HttpStatusCode.OK));
        }

        [Test]
        public async Task 鍵と秘密は新旧を並べて入れ替えられる()
        {
            foreach (var key in new[] { _rsaOld, _rsa })
                await AccessTokenAsync(await AssertionTokenAsync(Assertion(new RsaSecurityKey(key) { KeyId = "any" })));
            foreach (var secret in new[] { SecretOld, SecretNew })
                await AccessTokenAsync(await SecretTokenAsync("secret-client", secret));

            var client = KeyClient;
            client.PublicKeys = [_rsa.ExportSubjectPublicKeyInfoPem()];
            var secretClient = SecretClient;
            secretClient.Secrets = [SecretNew];
            await RestartAsync(Settings(client, secretClient));
            await AssertErrorAsync(await AssertionTokenAsync(Assertion(new RsaSecurityKey(_rsaOld))), "invalid_client");
            await AssertErrorAsync(await SecretTokenAsync("secret-client", SecretOld), "invalid_client");
            await AccessTokenAsync(await AssertionTokenAsync(RsaAssertion()));
            await AccessTokenAsync(await SecretTokenAsync("secret-client", SecretNew));
        }

        [Test]
        public async Task 証明のJWTは非対称の署名の方式と宛先の書き方を受ける()
        {
            foreach (var algorithm in new[] { SecurityAlgorithms.RsaSha256, SecurityAlgorithms.RsaSha512, SecurityAlgorithms.RsaSsaPssSha256, SecurityAlgorithms.RsaSsaPssSha384 })
                await AccessTokenAsync(await AssertionTokenAsync(Assertion(new RsaSecurityKey(_rsa), algorithm)));
            await AccessTokenAsync(await AssertionTokenAsync(Assertion(new ECDsaSecurityKey(_ecdsa), SecurityAlgorithms.EcdsaSha256)));
            foreach (var aud in new object[] { "https://localhost/", "https://localhost", "https://localhost/connect/token", new[] { "https://localhost/" } })
                await AccessTokenAsync(await AssertionTokenAsync(Assertion(new RsaSecurityKey(_rsa), aud: aud), clientId: "key-client"));
            await AccessTokenAsync(await AssertionTokenAsync(Assertion(new RsaSecurityKey(_rsa), typ: "client-authentication+jwt")));

            //P-384 / P-521 と証明書の PEM も鍵にできる
            using var p384 = ECDsa.Create(ECCurve.NamedCurves.nistP384);
            using var p521 = ECDsa.Create(ECCurve.NamedCurves.nistP521);
            using var certificate = new CertificateRequest("CN=client", _rsaOther, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1).CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
            var client = KeyClient;
            client.PublicKeys = [p384.ExportSubjectPublicKeyInfoPem(), p521.ExportSubjectPublicKeyInfoPem(), certificate.ExportCertificatePem()];
            await RestartAsync(Settings(client));
            await AccessTokenAsync(await AssertionTokenAsync(Assertion(new ECDsaSecurityKey(p384), SecurityAlgorithms.EcdsaSha384)));
            await AccessTokenAsync(await AssertionTokenAsync(Assertion(new ECDsaSecurityKey(p521), SecurityAlgorithms.EcdsaSha512)));
            await AccessTokenAsync(await AssertionTokenAsync(Assertion(new RsaSecurityKey(_rsaOther))));
        }

        [Test]
        public async Task 正しくない証明のJWTは断る()
        {
            var key = new RsaSecurityKey(_rsa);
            var publicKeyAsSecret = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_rsa.ExportSubjectPublicKeyInfoPem()));
            static string Encode(string json) => Base64UrlEncoder.Encode(json);
            var exp = _time.GetUtcNow().AddMinutes(5).ToUnixTimeSeconds();
            var unsigned = Encode("{\"alg\":\"none\",\"typ\":\"JWT\"}") + "." + Encode($"{{\"iss\":\"key-client\",\"sub\":\"key-client\",\"aud\":\"https://localhost/\",\"jti\":\"n\",\"exp\":{exp}}}") + ".";
            foreach (var (name, assertion) in new[]
            {
                ("別人の鍵", Assertion(new RsaSecurityKey(_rsaOther))),
                ("ほかのクライアントを名乗る", RsaAssertion("other-key-client")),
                ("対称鍵", Assertion(publicKeyAsSecret, SecurityAlgorithms.HmacSha256)),
                ("署名なし", unsigned),
                ("sub 違い", Assertion(key, sub: "other-key-client")),
                ("aud 違い", Assertion(key, aud: "https://other.test/")),
                ("aud が守る口", Assertion(key, aud: "https://localhost/mcp")),
                ("aud が 2 つ", Assertion(key, aud: new[] { "https://localhost/", "https://other.test/" })),
                ("期限切れ", Assertion(key, lifetime: TimeSpan.FromMinutes(-5))),
                ("期限が長すぎる", Assertion(key, lifetime: TimeSpan.FromMinutes(20))),
                ("期限なし", Assertion(key, noExpiration: true)),
                ("jti なし", Assertion(key, noJti: true)),
                ("ほかの用途の JWT", Assertion(key, typ: "at+jwt")),
                ("知らないクライアント", RsaAssertion("unknown")),
                ("JWT でない", "abc"),
            })
            {
                var response = await AssertionTokenAsync(assertion);
                Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized), name);
                Assert.That((await JsonAsync(response)).GetProperty("error").GetString(), Is.EqualTo("invalid_client"), name);
            }
            //client_id と証明の iss が違う
            await AssertErrorAsync(await AssertionTokenAsync(RsaAssertion(), clientId: "other-key-client"), "invalid_client");
        }

        [Test]
        public async Task 証明のJWTは一回だけ()
        {
            var assertion = Assertion(new RsaSecurityKey(_rsa), jti: "same");
            await AccessTokenAsync(await AssertionTokenAsync(assertion));
            await AssertErrorAsync(await AssertionTokenAsync(assertion), "invalid_client");
            await AssertErrorAsync(await AssertionTokenAsync(Assertion(new RsaSecurityKey(_rsa), jti: "same", lifetime: TimeSpan.FromMinutes(3))), "invalid_client");
            //別のクライアントの同じ番号は別のもの
            await AccessTokenAsync(await AssertionTokenAsync(Assertion(new RsaSecurityKey(_rsaOther), clientId: "other-key-client", jti: "same")));

            //同時に送っても 1 つだけ通る
            var concurrent = RsaAssertion();
            var results = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => Task.Run(() => AssertionTokenAsync(concurrent))));
            Assert.That(results.Count(r => r.StatusCode == HttpStatusCode.OK), Is.EqualTo(1));
        }

        [Test]
        public async Task 秘密が違う_無い_二つの方法で送ったクライアントは断る()
        {
            await AssertErrorAsync(await SecretTokenAsync("secret-client", SecretNew + "x"), "invalid_client");
            await AssertErrorAsync(await SecretTokenAsync("key-client", SecretNew), "invalid_client");
            await AssertErrorAsync(await TokenAsync(new() { ["grant_type"] = "client_credentials" }, basic: "secret-client:wrong"), "invalid_client");
            Assert.That((await TokenAsync(new() { ["grant_type"] = "client_credentials", ["client_id"] = "secret-client" })).StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            await AssertErrorAsync(await TokenAsync(new() { ["grant_type"] = "client_credentials", ["client_secret"] = SecretNew }, basic: "secret-client:" + SecretNew), "invalid_request");
            //自分で登録したクライアントは client_credentials を使えない
            await AssertErrorAsync(await SecretTokenAsync(await RegisterAsync(), SecretNew), "invalid_client");
            //認められていない取り方
            await AssertErrorAsync(await SecretTokenAsync("web", SecretNew), "unauthorized_client");
        }

        [Test]
        public async Task 秘密を持つWebアプリは認可コードと自分の戻り先だけを使え認証が必須()
        {
            await SendAsync(HttpMethod.Get, "test-login?user=u1");
            var (verifier, challenge) = Pkce();
            //全体の RedirectUris と PC の中に戻る URL は、前もって登録したクライアントには使えない
            foreach (var redirect in new[] { Callback, "http://localhost:1234/callback" })
                Assert.That((await SendAsync(HttpMethod.Get, AuthorizeUrl("web", challenge, redirect))).StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            //PKCE は必須のまま
            Assert.That((await SendAsync(HttpMethod.Get, $"connect/authorize?response_type=code&client_id=web&redirect_uri={Uri.EscapeDataString(WebCallback)}")).StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            //戻り先の無いクライアントは認可を始められない
            Assert.That((await SendAsync(HttpMethod.Get, AuthorizeUrl("secret-client", challenge, Callback))).StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));

            var consent = await (await SendAsync(HttpMethod.Get, AuthorizeUrl("web", challenge, WebCallback))).Content.ReadAsStringAsync();
            Assert.That(consent, Does.Contain("Web App"));
            var code = await AuthorizeAsync("web", challenge, WebCallback);
            Dictionary<string, string> form = new() { ["grant_type"] = "authorization_code", ["code"] = code, ["redirect_uri"] = WebCallback, ["client_id"] = "web", ["code_verifier"] = verifier };
            await AssertErrorAsync(await TokenAsync(form), "invalid_client");
            var token = await JsonAsync(await TokenAsync(form, basic: "web:" + SecretNew));
            var access = token.GetProperty("access_token").GetString()!;
            Assert.That(await (await SendAsync(HttpMethod.Get, "mcp", bearer: access)).Content.ReadAsStringAsync(), Is.EqualTo("u1|名前 u1|stamp-u1|web"));

            var refresh = token.GetProperty("refresh_token").GetString()!;
            await AssertErrorAsync(await RefreshAsync("web", refresh), "invalid_client");
            await AssertErrorAsync(await SendAsync(HttpMethod.Post, "connect/revoke", new FormUrlEncodedContent(new Dictionary<string, string> { ["token"] = refresh, ["client_id"] = "web" })), "invalid_client");
            Assert.That((await TokenAsync(new() { ["grant_type"] = "refresh_token", ["refresh_token"] = refresh }, basic: "web:" + SecretNew)).StatusCode, Is.EqualTo(HttpStatusCode.OK));

            Assert.That((await SendAsync(HttpMethod.Post, "connect/revoke", new FormUrlEncodedContent(new Dictionary<string, string> { ["token"] = access }), basic: "web:" + SecretNew)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(await CallAsync(access), Is.EqualTo(HttpStatusCode.Unauthorized));
        }

        [Test]
        public async Task 設定から消したクライアントのトークンは使えない()
        {
            await SendAsync(HttpMethod.Get, "test-login?user=u1");
            var (verifier, challenge) = Pkce();
            var code = await AuthorizeAsync("web", challenge, WebCallback);
            var web = await JsonAsync(await TokenAsync(new() { ["grant_type"] = "authorization_code", ["code"] = code, ["redirect_uri"] = WebCallback, ["code_verifier"] = verifier }, basic: "web:" + SecretNew));
            var service = await AccessTokenAsync(await SecretTokenAsync("secret-client", SecretNew));
            var access = web.GetProperty("access_token").GetString()!;

            await RestartAsync(CreateSettings());
            foreach (var token in new[] { access, service }) Assert.That(await CallAsync(token), Is.EqualTo(HttpStatusCode.OK));

            await RestartAsync(Settings(KeyClient));
            foreach (var token in new[] { access, service }) Assert.That(await CallAsync(token), Is.EqualTo(HttpStatusCode.Unauthorized));
            await AssertErrorAsync(await TokenAsync(new() { ["grant_type"] = "refresh_token", ["refresh_token"] = web.GetProperty("refresh_token").GetString()! }, basic: "web:" + SecretNew), "invalid_client");

            //クライアントは残っていても、サービスアカウントを外したら、それで取ったトークンは使えない
            await RestartAsync(Settings(new OAuthClientSettings { ClientId = "secret-client", Scopes = ["data.read"], RedirectUris = [WebCallback], Secrets = [SecretNew] }));
            Assert.That(await CallAsync(service), Is.EqualTo(HttpStatusCode.Unauthorized));
        }

        [Test]
        public async Task メタデータは使える認証方法と取り方だけを出す()
        {
            static string[] Values(System.Text.Json.JsonElement json, string name) => json.GetProperty(name).EnumerateArray().Select(e => e.GetString()!).ToArray();
            var server = await JsonAsync(await SendAsync(HttpMethod.Get, ".well-known/oauth-authorization-server"));
            foreach (var endpoint in new[] { "token", "revocation" })
            {
                Assert.That(Values(server, endpoint + "_endpoint_auth_methods_supported"), Is.EquivalentTo(new[] { "none", "client_secret_basic", "client_secret_post", "private_key_jwt" }));
                Assert.That(Values(server, endpoint + "_endpoint_auth_signing_alg_values_supported"), Does.Contain("RS256").And.Contain("PS256").And.Contain("ES256").And.Not.Contain("HS256").And.Not.Contain("none"));
            }
            Assert.That(server.GetProperty("revocation_endpoint").GetString(), Is.EqualTo("https://localhost/connect/revoke"));
            Assert.That(Values(server, "grant_types_supported"), Is.EquivalentTo(new[] { "authorization_code", "refresh_token", "client_credentials" }));
            Assert.That(Values(server, "scopes_supported"), Is.EquivalentTo(new[] { "data.read", "data.write", "offline_access" }));

            await RestartAsync(new OAuthServerSettings());
            server = await JsonAsync(await SendAsync(HttpMethod.Get, ".well-known/oauth-authorization-server"));
            Assert.That(Values(server, "token_endpoint_auth_methods_supported"), Is.EqualTo(new[] { "none" }));
            Assert.That(server.TryGetProperty("token_endpoint_auth_signing_alg_values_supported", out _), Is.False);
            Assert.That(Values(server, "grant_types_supported"), Is.EquivalentTo(new[] { "authorization_code", "refresh_token" }));
        }

        [Test]
        public void クライアントの設定の誤りは起動時に分かる言葉の例外()
        {
            using var weak = RSA.Create(1024);
            void AssertInvalid(string message, params Action<OAuthClientSettings>[] changes)
            {
                var clients = changes.Select(change =>
                {
                    var client = SecretClient;
                    change(client);
                    return client;
                }).ToArray();
                var error = Assert.Throws<InvalidOperationException>(() => OAuthRegisteredClient.Create(clients, CreateServiceAccounts()))!;
                Assert.That(error.Message, Does.Contain(string.Format(message, 1, 32)));
                Assert.That(error.Message, Does.Not.Contain(SecretOld).And.Not.Contain("shorty"));
            }
            var before = Extras.Server.Properties.Resources.Culture;
            Extras.Server.Properties.Resources.Culture = new System.Globalization.CultureInfo("ja-JP");
            try
            {
                AssertInvalid("ClientId が空", c => c.ClientId = "");
                AssertInvalid("ClientId が空", c => c.ClientId = "a:b");
                AssertInvalid("同じ ClientId", _ => { }, _ => { });
                AssertInvalid("Scopes が空", c => c.Scopes = []);
                AssertInvalid("ServiceAccount も RedirectUris もありません", c => c.ServiceAccount = "");
                AssertInvalid("ServiceAccounts に無い", c => c.ServiceAccount = "typo");
                AssertInvalid("PublicKeys も Secrets もありません", c => c.Secrets = []);
                AssertInvalid("Secrets の {0} 番目が短すぎます。{1} 文字", c => c.Secrets = ["shorty"]);
                AssertInvalid("PublicKeys の {0} 番目を公開鍵として読めません", c => c.PublicKeys = ["abc"]);
                AssertInvalid("PublicKeys の {0} 番目を公開鍵として読めません", c => c.PublicKeys = [weak.ExportSubjectPublicKeyInfoPem()]);
                AssertInvalid("PublicKeys の {0} 番目は秘密鍵です", c => c.PublicKeys = [_rsa.ExportPkcs8PrivateKeyPem()]);
                AssertInvalid("RedirectUris の {0} 番目は使えません", c => c.RedirectUris = ["http://web.test/cb"]);
                AssertInvalid("RedirectUris の {0} 番目は使えません", c => c.RedirectUris = ["https://web.test/cb#x"]);
                AssertInvalid("RedirectUris の {0} 番目は使えません", c => c.RedirectUris = ["/cb"]);
            }
            finally
            {
                Extras.Server.Properties.Resources.Culture = before;
            }
        }
    }
}
