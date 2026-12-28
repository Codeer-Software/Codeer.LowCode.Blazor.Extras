using Codeer.LowCode.Blazor.Extras.Server.Auth.OAuth;
using System.Net;

namespace Codeer.LowCode.Blazor.Extras.Test.Auth
{
    /// <summary>守る口ごとの宛先とスコープ・トークンの更新と失効。</summary>
    public class OAuthServerResourceTest : OAuthServerTestBase
    {
        [Test]
        public async Task 宛先を指定したトークンはその口だけで使える()
        {
            var (_, token, _) = await GetTokensAsync(resource: "https://localhost/api/v1");
            Assert.That(await CallAsync(token, "api/v1/records"), Is.EqualTo(HttpStatusCode.OK));
            var other = await SendAsync(HttpMethod.Get, "mcp", bearer: token);
            Assert.That(other.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(other.Headers.WwwAuthenticate.ToString(), Is.EqualTo("Bearer error=\"invalid_token\", resource_metadata=\"https://localhost/.well-known/oauth-protected-resource/mcp\""));

            //指定しなければ全部の口
            var (_, all, _) = await GetTokensAsync();
            Assert.That(await CallAsync(all, "api/v1/records"), Is.EqualTo(HttpStatusCode.OK));
            Assert.That(await CallAsync(all), Is.EqualTo(HttpStatusCode.OK));
            //前方一致はセグメント単位 (/api/v10 は /api/v1 の口ではない = どの口でもないので通さない)
            Assert.That(await CallAsync(all, "api/v10"), Is.EqualTo(HttpStatusCode.Unauthorized));
        }

        [Test]
        public async Task 認証のミドルウェアより前に解決してもトークンのユーザーが入り口もそのまま動く()
        {
            var (_, token, _) = await GetTokensAsync(resource: "https://localhost/api/v1");
            var response = await SendAsync(HttpMethod.Get, "api/v1/records", bearer: token, early: true);
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(response.Headers.GetValues(EarlyHeader), Is.EqualTo(new[] { "u1" }));
            Assert.That(await response.Content.ReadAsStringAsync(), Does.StartWith("u1|"));

            var wrong = await SendAsync(HttpMethod.Get, "mcp", bearer: token, early: true);
            Assert.That(wrong.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(wrong.Headers.GetValues(EarlyHeader), Is.EqualTo(new[] { "none" }));
        }

        [Test]
        public async Task 複数の宛先と知らない宛先は断る()
        {
            var clientId = await RegisterAsync();
            await SendAsync(HttpMethod.Get, "test-login?user=u1");
            var (_, challenge) = Pkce();
            foreach (var resource in new[] { "https://localhost/mcp&resource=https://localhost/api/v1", "https://localhost/api/v1/records", "https://localhost/", "api/v1" })
            {
                var response = await SendAsync(HttpMethod.Get, AuthorizeUrl(clientId, challenge) + "&resource=" + resource);
                Assert.That(response.Headers.Location?.Query ?? string.Empty, Does.Contain("error=invalid_target").And.Contain("state=xyz"), resource);
            }
        }

        [Test]
        public async Task トークンの要求で宛先を絞れるが認可の外には広げられない()
        {
            var (clientId, _, refreshToken) = await GetTokensAsync(scope: "data.read data.write");
            var narrowed = await JsonAsync(await TokenAsync(new() { ["grant_type"] = "refresh_token", ["refresh_token"] = refreshToken, ["client_id"] = clientId, ["resource"] = "https://localhost/mcp" }));
            Assert.That(narrowed.GetProperty("scope").GetString(), Is.EqualTo("data.read"));
            var token = narrowed.GetProperty("access_token").GetString()!;
            Assert.That(await CallAsync(token), Is.EqualTo(HttpStatusCode.OK));
            Assert.That(await CallAsync(token, "api/v1/records"), Is.EqualTo(HttpStatusCode.Unauthorized));
            //リフレッシュトークンは認可された全部の口のまま
            var next = await JsonAsync(await RefreshAsync(clientId, narrowed.GetProperty("refresh_token").GetString()!));
            Assert.That(await CallAsync(next.GetProperty("access_token").GetString()!, "api/v1/records", HttpMethod.Post), Is.EqualTo(HttpStatusCode.OK));

            var (clientId2, _, mcpOnly) = await GetTokensAsync(resource: "https://localhost/mcp");
            await AssertErrorAsync(await TokenAsync(new() { ["grant_type"] = "refresh_token", ["refresh_token"] = mcpOnly, ["client_id"] = clientId2, ["resource"] = "https://localhost/api/v1" }), "invalid_target");
        }

        [Test]
        public async Task メタデータは口ごとで口が一つのときだけパスなしでも出す()
        {
            var api = await JsonAsync(await SendAsync(HttpMethod.Get, ".well-known/oauth-protected-resource/api/v1"));
            Assert.That(api.GetProperty("resource").GetString(), Is.EqualTo("https://localhost/api/v1"));
            Assert.That(api.GetProperty("scopes_supported").EnumerateArray().Select(e => e.GetString()), Is.EqualTo(new[] { "data.read", "data.write" }));
            var mcp = await JsonAsync(await SendAsync(HttpMethod.Get, ".well-known/oauth-protected-resource/mcp"));
            Assert.That(mcp.GetProperty("scopes_supported").EnumerateArray().Select(e => e.GetString()), Is.EqualTo(new[] { "data.read" }));
            Assert.That((await SendAsync(HttpMethod.Get, ".well-known/oauth-protected-resource")).StatusCode, Is.EqualTo(HttpStatusCode.NotFound));

            await RestartAsync(CreateSettings(), [new("/mcp", [OAuthScopes.DataRead])]);
            Assert.That((await JsonAsync(await SendAsync(HttpMethod.Get, ".well-known/oauth-protected-resource"))).GetProperty("resource").GetString(), Is.EqualTo("https://localhost/mcp"));
        }

        [Test]
        public async Task 有効なスコープはトークンとその口の共通部分で足りなければ403で理由を返す()
        {
            var (_, token, _) = await GetTokensAsync(scope: "data.read data.write");
            Assert.That(await CallAsync(token, "api/v1/records", HttpMethod.Post), Is.EqualTo(HttpStatusCode.OK));
            //同じトークンでも、書くスコープの無い口では書けない
            var forbidden = await SendAsync(HttpMethod.Post, "mcp", bearer: token);
            Assert.That(forbidden.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(forbidden.Headers.WwwAuthenticate.ToString(),
                Is.EqualTo("Bearer error=\"insufficient_scope\", scope=\"data.write\", resource_metadata=\"https://localhost/.well-known/oauth-protected-resource/mcp\""));

            var (_, readOnly, _) = await GetTokensAsync(scope: "data.read");
            Assert.That(await CallAsync(readOnly, "api/v1/records", HttpMethod.Post), Is.EqualTo(HttpStatusCode.Forbidden));
            //書くスコープは読むスコープを含まない
            var (_, writeOnly, _) = await GetTokensAsync(scope: "data.write");
            Assert.That(await CallAsync(writeOnly, "api/v1/records", HttpMethod.Post), Is.EqualTo(HttpStatusCode.OK));
            Assert.That(await CallAsync(writeOnly, "api/v1/records"), Is.EqualTo(HttpStatusCode.Forbidden));

            //スコープ以外の理由で断った要求には、スコープ不足と書かない
            var other = await SendAsync(HttpMethod.Get, "api/v1/other", bearer: readOnly);
            Assert.That(other.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(other.Headers.WwwAuthenticate, Is.Empty);
        }

        [Test]
        public async Task 出せるスコープが一つも無い要求は断り出せるものがあればそれだけを出す()
        {
            var clientId = await RegisterAsync();
            await SendAsync(HttpMethod.Get, "test-login?user=u1");
            var (verifier, challenge) = Pkce();
            foreach (var (scope, resource) in new (string, string?)[] { ("openid profile", null), ("offline_access", null), ("data.write", "https://localhost/mcp") })
            {
                var rejected = await SendAsync(HttpMethod.Get, AuthorizeUrl(clientId, challenge, scope: scope, resource: resource));
                Assert.That(rejected.Headers.Location?.Query ?? string.Empty, Does.Contain("error=invalid_scope"), scope);
            }

            var token = await JsonAsync(await CodeTokenAsync(clientId, await AuthorizeAsync(clientId, challenge, scope: "openid data.read unknown"), verifier));
            Assert.That(token.GetProperty("scope").GetString()!.Split(' '), Is.EquivalentTo(new[] { "data.read", "offline_access" }));
            Assert.That(token.TryGetProperty("id_token", out _), Is.False);

            //指定が無ければ宛先の口の全部
            var (verifier2, challenge2) = Pkce();
            var all = await JsonAsync(await CodeTokenAsync(clientId, await AuthorizeAsync(clientId, challenge2, scope: null, resource: "https://localhost/api/v1"), verifier2));
            Assert.That(all.GetProperty("scope").GetString()!.Split(' '), Is.EquivalentTo(new[] { "data.read", "data.write", "offline_access" }));
        }

        [TestCase("ja-JP", "データを読む", "データを追加・変更・削除する")]
        [TestCase("en", "Read data", "Add, change, and delete data")]
        public async Task 同意画面はできることを利用者の言葉で一行ずつ出す(string culture, string read, string write)
        {
            var before = Extras.Server.Properties.Resources.Culture;
            Extras.Server.Properties.Resources.Culture = new System.Globalization.CultureInfo(culture);
            try
            {
                var clientId = await RegisterAsync();
                await SendAsync(HttpMethod.Get, "test-login?user=u1");
                var html = WebUtility.HtmlDecode(await (await SendAsync(HttpMethod.Get, AuthorizeUrl(clientId, Pkce().Challenge, scope: "data.read data.write"))).Content.ReadAsStringAsync());
                Assert.That(html, Does.Contain($"<li>{read}</li><li>{write}</li>"));
                var readOnly = WebUtility.HtmlDecode(await (await SendAsync(HttpMethod.Get, AuthorizeUrl(clientId, Pkce().Challenge))).Content.ReadAsStringAsync());
                Assert.That(readOnly, Does.Contain($"<li>{read}</li>").And.Not.Contain(write));
            }
            finally
            {
                Extras.Server.Properties.Resources.Culture = before;
            }
        }

        [Test]
        public async Task 同意はスコープと宛先に結び付く()
        {
            var clientId = await RegisterAsync();
            await SendAsync(HttpMethod.Get, "test-login?user=u1");
            var form = HiddenInputs(await (await SendAsync(HttpMethod.Get, AuthorizeUrl(clientId, Pkce().Challenge, resource: "https://localhost/api/v1"))).Content.ReadAsStringAsync());
            form["consent_decision"] = "allow";
            foreach (var (key, value) in new[] { ("scope", "data.read data.write"), ("resource", "https://localhost/mcp") })
            {
                //許可した後に書き換えた要求は、もう一度同意画面に戻る
                var changed = new Dictionary<string, string>(form) { [key] = value };
                Assert.That((await SendAsync(HttpMethod.Post, "connect/authorize", new FormUrlEncodedContent(changed))).StatusCode, Is.EqualTo(HttpStatusCode.OK), key);
            }
            Assert.That((await SendAsync(HttpMethod.Post, "connect/authorize", new FormUrlEncodedContent(form))).StatusCode, Is.EqualTo(HttpStatusCode.Redirect));
        }

        [Test]
        public async Task 無効なトークンは401でinvalid_tokenを返しトークンはヘッダーでしか受けない()
        {
            var invalid = await SendAsync(HttpMethod.Get, "mcp", bearer: "abc");
            Assert.That(invalid.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(invalid.Headers.WwwAuthenticate.ToString(), Does.StartWith("Bearer error=\"invalid_token\", resource_metadata="));

            var (_, token, refreshToken) = await GetTokensAsync();
            Assert.That((await SendAsync(HttpMethod.Get, "mcp?access_token=" + Uri.EscapeDataString(token))).StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            //リフレッシュトークンはアクセストークンにならない
            Assert.That(await CallAsync(refreshToken), Is.EqualTo(HttpStatusCode.Unauthorized));
            //寿命が切れたら使えない
            _time.Offset = TimeSpan.FromMinutes(66);
            Assert.That(await CallAsync(token), Is.EqualTo(HttpStatusCode.Unauthorized));
        }

        [Test]
        public async Task リフレッシュトークンは使うたびに替わり30秒を過ぎた再使用で系列が無効になる()
        {
            var (clientId, access1, refresh1) = await GetTokensAsync();
            var second = await JsonAsync(await RefreshAsync(clientId, refresh1));
            var refresh2 = second.GetProperty("refresh_token").GetString()!;
            var access2 = second.GetProperty("access_token").GetString()!;
            Assert.That(refresh2, Is.Not.EqualTo(refresh1));

            //応答を受け取れなかったクライアントのやり直し
            _time.Offset = TimeSpan.FromSeconds(20);
            var retried = await RefreshAsync(clientId, refresh1);
            Assert.That(retried.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            var refreshRetried = (await JsonAsync(retried)).GetProperty("refresh_token").GetString()!;

            //別の認可の系列は巻き込まない
            var (otherClient, otherAccess, otherRefresh) = await GetTokensAsync("u1");

            //猶予は最初に使ったときから数える (やり直しで延びない)
            _time.Offset = TimeSpan.FromSeconds(40);
            Assert.That(await CallAsync(access2), Is.EqualTo(HttpStatusCode.OK));
            await AssertErrorAsync(await RefreshAsync(clientId, refresh1), "invalid_grant");
            foreach (var access in new[] { access1, access2 }) Assert.That(await CallAsync(access), Is.EqualTo(HttpStatusCode.Unauthorized));
            foreach (var refresh in new[] { refresh2, refreshRetried }) await AssertErrorAsync(await RefreshAsync(clientId, refresh), "invalid_grant");

            Assert.That(await CallAsync(otherAccess), Is.EqualTo(HttpStatusCode.OK));
            Assert.That((await RefreshAsync(otherClient, otherRefresh)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        }

        //やり直しで出たトークンが別の番号を持つと、盗んだ側と正しい側が別々に更新を続けられる
        [Test]
        public async Task 猶予の中のやり直しで出たリフレッシュトークンは片方を使った後のもう片方が再使用になる()
        {
            var (clientId, _, refresh1) = await GetTokensAsync();
            var refresh2 = (await JsonAsync(await RefreshAsync(clientId, refresh1))).GetProperty("refresh_token").GetString()!;
            _time.Offset = TimeSpan.FromSeconds(20);
            var refreshRetried = (await JsonAsync(await RefreshAsync(clientId, refresh1))).GetProperty("refresh_token").GetString()!;

            var third = await JsonAsync(await RefreshAsync(clientId, refresh2));
            var access3 = third.GetProperty("access_token").GetString()!;
            Assert.That(await CallAsync(access3), Is.EqualTo(HttpStatusCode.OK));

            //やり直しで出た方は、最初に出た方と同じ番号 = 使用済み
            _time.Offset = TimeSpan.FromSeconds(60);
            await AssertErrorAsync(await RefreshAsync(clientId, refreshRetried), "invalid_grant");
            Assert.That(await CallAsync(access3), Is.EqualTo(HttpStatusCode.Unauthorized));
            await AssertErrorAsync(await RefreshAsync(clientId, third.GetProperty("refresh_token").GetString()!), "invalid_grant");
        }

        [Test]
        public async Task 更新の要求のスコープは認可したものとの共通部分だけが出て一つも無ければ断る()
        {
            var (clientId, _, refreshToken) = await GetTokensAsync(resource: "https://localhost/mcp", scope: "data.read data.write");
            Dictionary<string, string> Form(string token, string scope) => new() { ["grant_type"] = "refresh_token", ["refresh_token"] = token, ["client_id"] = clientId, ["scope"] = scope };
            await AssertErrorAsync(await TokenAsync(Form(refreshToken, "data.write")), "invalid_scope");
            await AssertErrorAsync(await TokenAsync(Form(refreshToken, "offline_access")), "invalid_scope");

            var response = await TokenAsync(Form(refreshToken, "data.read data.write"));
            var token = await JsonAsync(response);
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), token.ToString());
            Assert.That(token.GetProperty("scope").GetString(), Does.Contain("data.read").And.Not.Contain("data.write"));
            Assert.That(await CallAsync(token.GetProperty("access_token").GetString()!), Is.EqualTo(HttpStatusCode.OK));
            Assert.That((await RefreshAsync(clientId, token.GetProperty("refresh_token").GetString()!)).StatusCode, Is.EqualTo(HttpStatusCode.OK));

            //読むだけに絞って更新しても、読み書きの認可は次の更新で戻る
            (clientId, _, refreshToken) = await GetTokensAsync(resource: "https://localhost/api/v1", scope: "data.read data.write");
            var narrowed = await JsonAsync(await TokenAsync(Form(refreshToken, "data.read")));
            Assert.That(await CallAsync(narrowed.GetProperty("access_token").GetString()!, "api/v1/records", HttpMethod.Post), Is.EqualTo(HttpStatusCode.Forbidden));
            var full = await JsonAsync(await RefreshAsync(clientId, narrowed.GetProperty("refresh_token").GetString()!));
            Assert.That(await CallAsync(full.GetProperty("access_token").GetString()!, "api/v1/records", HttpMethod.Post), Is.EqualTo(HttpStatusCode.OK));
        }

        [Test]
        public async Task 断った更新の要求はリフレッシュトークンを使ったことにしない()
        {
            var (clientId, _, refreshToken) = await GetTokensAsync();
            await AssertErrorAsync(await TokenAsync(new() { ["grant_type"] = "refresh_token", ["refresh_token"] = refreshToken, ["client_id"] = clientId, ["resource"] = "https://other.test/" }), "invalid_target");
            _time.Offset = TimeSpan.FromMinutes(5);
            Assert.That((await RefreshAsync(clientId, refreshToken)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        }

        [Test]
        public async Task 認可コードの再使用はそのコードから出したトークンも無効にする()
        {
            var clientId = await RegisterAsync();
            await SendAsync(HttpMethod.Get, "test-login?user=u1");
            var (verifier, challenge) = Pkce();
            var code = await AuthorizeAsync(clientId, challenge);
            var token = (await JsonAsync(await CodeTokenAsync(clientId, code, verifier))).GetProperty("access_token").GetString()!;
            Assert.That(await CallAsync(token), Is.EqualTo(HttpStatusCode.OK));
            await AssertErrorAsync(await CodeTokenAsync(clientId, code, verifier), "invalid_grant");
            Assert.That(await CallAsync(token), Is.EqualTo(HttpStatusCode.Unauthorized));
        }

        [TestCase(true)]
        [TestCase(false)]
        public async Task 失効の口はどちらのトークンでも系列を無効にする(bool byRefreshToken)
        {
            var (clientId, access, refresh) = await GetTokensAsync();
            var next = await JsonAsync(await RefreshAsync(clientId, refresh));
            var response = await SendAsync(HttpMethod.Post, "connect/revoke", new FormUrlEncodedContent(new Dictionary<string, string> { ["token"] = byRefreshToken ? refresh : access, ["client_id"] = clientId }));
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
            Assert.That(await CallAsync(access), Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(await CallAsync(next.GetProperty("access_token").GetString()!), Is.EqualTo(HttpStatusCode.Unauthorized));
            await AssertErrorAsync(await RefreshAsync(clientId, next.GetProperty("refresh_token").GetString()!), "invalid_grant");
        }

        [Test]
        public async Task 失効の口は知らないトークンなら200で別のクライアントのトークンは無効にしない()
        {
            var (clientId, access, refresh) = await GetTokensAsync();
            var other = await RegisterAsync(name: "Other");
            Task<HttpResponseMessage> RevokeAsync(string token, string? client)
            {
                var form = new Dictionary<string, string> { ["token"] = token };
                if (client != null) form["client_id"] = client;
                return SendAsync(HttpMethod.Post, "connect/revoke", new FormUrlEncodedContent(form));
            }
            Assert.That((await RevokeAsync("unknown", clientId)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
            foreach (var token in new[] { access, refresh })
                Assert.That((await RevokeAsync(token, other)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
            await AssertErrorAsync(await RevokeAsync(refresh, null), "invalid_client");
            await AssertErrorAsync(await RevokeAsync(refresh, "unknown-client"), "invalid_client");
            Assert.That(await CallAsync(access), Is.EqualTo(HttpStatusCode.OK));
            Assert.That((await RefreshAsync(clientId, refresh)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        }

        [Test]
        public async Task キャッシュの読み書きに失敗したら通さない()
        {
            var (clientId, access, refresh) = await GetTokensAsync();
            //TestServer は処理されなかった例外をそのまま投げる (実際のサーバーでは 500)
            _cache.FailRead = true;
            Assert.ThrowsAsync<IOException>(() => CallAsync(access));
            Assert.ThrowsAsync<IOException>(() => RefreshAsync(clientId, refresh));
            _cache.FailRead = false;
            _cache.FailWrite = true;
            Assert.ThrowsAsync<IOException>(() => RefreshAsync(clientId, refresh));
            Assert.ThrowsAsync<IOException>(() => SendAsync(HttpMethod.Post, "connect/revoke", new FormUrlEncodedContent(new Dictionary<string, string> { ["token"] = access, ["client_id"] = clientId })));
            _cache.FailWrite = false;
            Assert.That(await CallAsync(access), Is.EqualTo(HttpStatusCode.OK));
        }

        [Test]
        public async Task 自分で登録するクライアントを認めない設定では登録の口が無い()
        {
            await RestartAsync(new OAuthServerSettings { AllowLoopbackRedirect = false });
            Assert.That((await SendAsync(HttpMethod.Post, "connect/register", new StringContent("{}"))).StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            var server = await JsonAsync(await SendAsync(HttpMethod.Get, ".well-known/oauth-authorization-server"));
            Assert.That(server.TryGetProperty("registration_endpoint", out _), Is.False);
        }

        [Test]
        public void 守る口の設定の誤りは起動時に例外()
        {
            foreach (var resources in new OAuthResource[][] { [], [new("mcp", ["data.read"])], [new("/", ["data.read"])], [new("/mcp", [])], [new("/mcp", ["data.read"]), new("/MCP/", ["data.read"])] })
                Assert.Throws<InvalidOperationException>(() => new OAuthServerState(new OAuthServerSettings(), resources, _ => null, [], null, "Cookies"));
        }
    }
}
