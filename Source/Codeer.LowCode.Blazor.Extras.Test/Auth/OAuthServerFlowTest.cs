using Codeer.LowCode.Blazor.Extras.Server.Auth.OAuth;
using Microsoft.Extensions.DependencyInjection;
using System.Net;
using System.Text;
using System.Text.Json;

namespace Codeer.LowCode.Blazor.Extras.Test.Auth
{
    /// <summary>
    /// OAuthServer (アプリに組み込む認可サーバー) を TestServer で通す: 守る口の 401 → メタデータ → クライアントの登録 → 認可 (ログイン・同意) → トークン → 守る口。
    /// </summary>
    public class OAuthServerFlowTest : OAuthServerTestBase
    {
        [Test]
        public async Task トークンの無い要求は401でメタデータの場所を返しメタデータから認可サーバーと登録の口が分かる()
        {
            var unauthorized = await SendAsync(HttpMethod.Get, "mcp");
            Assert.That(unauthorized.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            var challenge = unauthorized.Headers.WwwAuthenticate.ToString();
            Assert.That(challenge, Is.EqualTo("Bearer resource_metadata=\"https://localhost/.well-known/oauth-protected-resource/mcp\""));

            var resource = await JsonAsync(await SendAsync(HttpMethod.Get, ".well-known/oauth-protected-resource/mcp"));
            Assert.That(resource.GetProperty("resource").GetString(), Is.EqualTo("https://localhost/mcp"));
            Assert.That(resource.GetProperty("authorization_servers")[0].GetString(), Is.EqualTo("https://localhost/"));

            var server = await JsonAsync(await SendAsync(HttpMethod.Get, ".well-known/oauth-authorization-server"));
            Assert.That(server.GetProperty("issuer").GetString(), Is.EqualTo("https://localhost/"));
            Assert.That(server.GetProperty("authorization_endpoint").GetString(), Is.EqualTo("https://localhost/connect/authorize"));
            Assert.That(server.GetProperty("token_endpoint").GetString(), Is.EqualTo("https://localhost/connect/token"));
            Assert.That(server.GetProperty("registration_endpoint").GetString(), Is.EqualTo("https://localhost/connect/register"));
            Assert.That(server.GetProperty("code_challenge_methods_supported").EnumerateArray().Select(e => e.GetString()), Is.EqualTo(new[] { "S256" }));
            Assert.That(server.GetProperty("scopes_supported").EnumerateArray().Select(e => e.GetString()), Does.Contain("data.read").And.Contain("offline_access"));
        }

        [Test]
        public async Task 登録からトークンまで通り守る口はトークンのユーザーで動く()
        {
            var clientId = await RegisterAsync();
            var (verifier, challenge) = Pkce();

            //未ログインの認可要求はログイン画面へ (戻り先は同じ認可要求)
            var toLogin = await SendAsync(HttpMethod.Get, AuthorizeUrl(clientId, challenge));
            Assert.That(toLogin.StatusCode, Is.EqualTo(HttpStatusCode.Redirect));
            var loginUrl = toLogin.Headers.Location!.OriginalString;
            Assert.That(loginUrl, Does.StartWith("/login.html?returnUrl="));
            var returnUrl = Uri.UnescapeDataString(loginUrl["/login.html?returnUrl=".Length..]);
            Assert.That(returnUrl, Does.StartWith("/connect/authorize?"));

            await SendAsync(HttpMethod.Get, "test-login?user=u1");

            //ログインの後に戻ると同意画面 (クライアントの名前・ユーザー・戻り先が出る)
            var consent = await (await SendAsync(HttpMethod.Get, returnUrl)).Content.ReadAsStringAsync();
            Assert.That(consent, Does.Contain("Test Client").And.Contain("名前 u1").And.Contain(Callback));

            var code = await AuthorizeAsync(clientId, challenge);
            var token = await JsonAsync(await CodeTokenAsync(clientId, code, verifier));
            Assert.That(token.GetProperty("token_type").GetString(), Is.EqualTo("Bearer"));
            var accessToken = token.GetProperty("access_token").GetString()!;
            var refreshToken = token.GetProperty("refresh_token").GetString()!;

            //守る口は Cookie なしでトークンだけで通り、ユーザーは Cookie と同じ形で読める
            _cookie = null;
            var called = await SendAsync(HttpMethod.Get, "mcp", bearer: accessToken);
            Assert.That(called.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(await called.Content.ReadAsStringAsync(), Is.EqualTo("u1|名前 u1|stamp-u1|Test Client (client.test)"));

            //アクセストークンでは Cookie で守る口に入れない
            Assert.That((await SendAsync(HttpMethod.Get, "api/cookie-only", bearer: accessToken)).StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));

            //リフレッシュトークンで新しいアクセストークンとリフレッシュトークンが出る
            var refreshed = await JsonAsync(await TokenAsync(new() { ["grant_type"] = "refresh_token", ["refresh_token"] = refreshToken, ["client_id"] = clientId }));
            var newAccessToken = refreshed.GetProperty("access_token").GetString()!;
            Assert.That(refreshed.GetProperty("refresh_token").GetString(), Is.Not.Empty);
            Assert.That(await (await SendAsync(HttpMethod.Get, "mcp", bearer: newAccessToken)).Content.ReadAsStringAsync(), Does.StartWith("u1|"));
        }

        [Test]
        public async Task 認可コードは一回だけで検証子が違えば通らない()
        {
            var clientId = await RegisterAsync();
            await SendAsync(HttpMethod.Get, "test-login?user=u1");

            var (verifier, challenge) = Pkce();
            var code = await AuthorizeAsync(clientId, challenge);
            Assert.That((await CodeTokenAsync(clientId, code, verifier)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
            var again = await CodeTokenAsync(clientId, code, verifier);
            Assert.That(again.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That((await JsonAsync(again)).GetProperty("error").GetString(), Is.EqualTo("invalid_grant"));

            var (_, challenge2) = Pkce();
            var code2 = await AuthorizeAsync(clientId, challenge2);
            var wrong = await CodeTokenAsync(clientId, code2, Pkce().Verifier);
            Assert.That(wrong.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That((await JsonAsync(wrong)).GetProperty("error").GetString(), Is.EqualTo("invalid_grant"));

            //別のクライアントは他人の認可コードを使えない
            var (verifier3, challenge3) = Pkce();
            var code3 = await AuthorizeAsync(clientId, challenge3);
            var other = await RegisterAsync(name: "Other");
            Assert.That((await CodeTokenAsync(other, code3, verifier3)).StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        }

        [Test]
        public async Task PKCEの無い認可要求は断る()
        {
            var clientId = await RegisterAsync();
            await SendAsync(HttpMethod.Get, "test-login?user=u1");
            var response = await SendAsync(HttpMethod.Get, $"connect/authorize?response_type=code&client_id={Uri.EscapeDataString(clientId)}&redirect_uri={Uri.EscapeDataString(Callback)}&state=xyz");
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(await response.Content.ReadAsStringAsync(), Does.Contain("code_challenge"));
            //そのまま送る方式 (plain) も受けない
            var plain = await SendAsync(HttpMethod.Get, AuthorizeUrl(clientId, "abc").Replace("code_challenge_method=S256", "code_challenge_method=plain"));
            Assert.That(plain.StatusCode, Is.Not.EqualTo(HttpStatusCode.OK));
            Assert.That(plain.Headers.Location?.Query ?? string.Empty, Does.Not.Contain("code="));
        }

        [Test]
        public async Task 認めていない戻り先は登録できず登録していない戻り先への認可要求は戻り先へ送らない()
        {
            var evil = await SendAsync(HttpMethod.Post, "connect/register",
                new StringContent(JsonSerializer.Serialize(new { redirect_uris = new[] { "https://evil.test/callback" } }), Encoding.UTF8, "application/json"));
            Assert.That(evil.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That((await JsonAsync(evil)).GetProperty("error").GetString(), Is.EqualTo("invalid_redirect_uri"));
            //認めた戻り先と一緒なら、認めた分だけを登録する
            var mixed = await SendAsync(HttpMethod.Post, "connect/register",
                new StringContent(JsonSerializer.Serialize(new { redirect_uris = new[] { Callback, "https://evil.test/callback" } }), Encoding.UTF8, "application/json"));
            Assert.That(mixed.StatusCode, Is.EqualTo(HttpStatusCode.Created));
            var registered = await JsonAsync(mixed);
            Assert.That(registered.GetProperty("redirect_uris").EnumerateArray().Select(e => e.GetString()), Is.EqualTo(new[] { Callback }));

            var clientId = registered.GetProperty("client_id").GetString()!;
            await SendAsync(HttpMethod.Get, "test-login?user=u1");
            var (_, challenge) = Pkce();
            foreach (var (id, redirect) in new[] { (clientId, "https://evil.test/callback"), ("forged-client-id", Callback), (clientId + "x", Callback) })
            {
                var response = await SendAsync(HttpMethod.Get, AuthorizeUrl(id, challenge, redirect));
                Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest).Or.EqualTo(HttpStatusCode.Unauthorized), $"{id} {redirect}");
                Assert.That(response.Headers.Location, Is.Null);
            }
        }

        [Test]
        public async Task PCの中に戻るURLはポートを問わず認め設定で止められる()
        {
            var clientId = await RegisterAsync("http://localhost/callback", "Local");
            await SendAsync(HttpMethod.Get, "test-login?user=u1");
            var (verifier, challenge) = Pkce();
            var code = await AuthorizeAsync(clientId, challenge, "http://localhost:3118/callback");
            var token = await CodeTokenAsync(clientId, code, verifier, "http://localhost:3118/callback");
            Assert.That(token.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            var refreshToken = (await JsonAsync(token)).GetProperty("refresh_token").GetString()!;

            //パスが違えば別の戻り先
            var other = await SendAsync(HttpMethod.Get, AuthorizeUrl(clientId, challenge, "http://localhost:3118/other"));
            Assert.That(other.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));

            var state = _app.Services.GetRequiredService<OAuthServerState>();
            state.Settings.AllowLoopbackRedirect = false;
            Assert.That(state.IsAllowedRedirectUri("http://localhost/callback"), Is.False);
            Assert.That(state.IsAllowedRedirectUri("http://127.0.0.1:5000/cb"), Is.False);
            //止める前に登録したクライアントも、認可とトークンの更新ができなくなる
            Assert.That((await SendAsync(HttpMethod.Get, AuthorizeUrl(clientId, challenge, "http://localhost:3118/callback"))).StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That((await TokenAsync(new() { ["grant_type"] = "refresh_token", ["refresh_token"] = refreshToken, ["client_id"] = clientId })).StatusCode, Is.Not.EqualTo(HttpStatusCode.OK));
            state.Settings.AllowLoopbackRedirect = true;
            Assert.That(state.IsAllowedRedirectUri("http://127.0.0.1:5000/cb"), Is.True);
            //PC の中でない http・https の localhost・ユーザー情報つきは認めない
            Assert.That(state.IsAllowedRedirectUri("http://example.test/cb"), Is.False);
            Assert.That(state.IsAllowedRedirectUri("http://localhost.evil.test/cb"), Is.False);
            Assert.That(state.IsAllowedRedirectUri("http://user@localhost/cb"), Is.False);
        }

        //戻り先をいくつも登録したクライアント: 残っている戻り先があっても、外した戻り先で許可したトークンは止まる
        [Test]
        public async Task 認可で使った戻り先を設定から外すとその戻り先で取ったトークンだけが使えなくなる()
        {
            var registered = await SendAsync(HttpMethod.Post, "connect/register",
                new StringContent(JsonSerializer.Serialize(new { client_name = "Multi", redirect_uris = new[] { "http://localhost/cb", Callback } }), Encoding.UTF8, "application/json"));
            var clientId = (await JsonAsync(registered)).GetProperty("client_id").GetString()!;
            await SendAsync(HttpMethod.Get, "test-login?user=u1");
            async Task<(string Access, string Refresh)> TokensAsync(string redirect)
            {
                var (verifier, challenge) = Pkce();
                var response = await CodeTokenAsync(clientId, await AuthorizeAsync(clientId, challenge, redirect), verifier, redirect);
                Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
                var token = await JsonAsync(response);
                return (token.GetProperty("access_token").GetString()!, token.GetProperty("refresh_token").GetString()!);
            }
            var web = await TokensAsync(Callback);
            var local = await TokensAsync("http://localhost:3118/cb");

            //監査の表示のホストは、登録した最初の戻り先ではなく、認可で使った戻り先
            async Task<string> ClientAsync(string access) => (await (await SendAsync(HttpMethod.Get, "mcp", bearer: access)).Content.ReadAsStringAsync()).Split('|').Last();
            Assert.That(await ClientAsync(web.Access), Is.EqualTo("Multi (client.test)"));
            Assert.That(await ClientAsync(local.Access), Is.EqualTo("Multi (localhost)"));

            //更新しても、認可で使った戻り先を引き継ぐ
            var refreshed = await JsonAsync(await RefreshAsync(clientId, web.Refresh));
            var refreshedAccess = refreshed.GetProperty("access_token").GetString()!;
            Assert.That(await ClientAsync(refreshedAccess), Is.EqualTo("Multi (client.test)"));

            _app.Services.GetRequiredService<OAuthServerState>().Settings.RedirectUris = [];
            foreach (var access in new[] { web.Access, refreshedAccess }) Assert.That(await CallAsync(access), Is.EqualTo(HttpStatusCode.Unauthorized));
            await AssertErrorAsync(await RefreshAsync(clientId, refreshed.GetProperty("refresh_token").GetString()!), "invalid_grant");
            //残っている戻り先で許可したトークンはそのまま
            Assert.That(await CallAsync(local.Access), Is.EqualTo(HttpStatusCode.OK));
            Assert.That((await RefreshAsync(clientId, local.Refresh)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        }

        [Test]
        public async Task 同意のトークンが無い許可と別の要求の同意のトークンは同意画面に戻る()
        {
            var clientId = await RegisterAsync();
            await SendAsync(HttpMethod.Get, "test-login?user=u1");
            var (_, challenge) = Pkce();

            var page = await SendAsync(HttpMethod.Get, AuthorizeUrl(clientId, challenge));
            var form = HiddenInputs(await page.Content.ReadAsStringAsync());
            var token = form["consent_token"];

            //トークンなしで「許可」だけ送っても通らない (ほかのサイトから送らせる攻撃)
            form.Remove("consent_token");
            form["consent_decision"] = "allow";
            Assert.That((await SendAsync(HttpMethod.Post, "connect/authorize", new FormUrlEncodedContent(form))).StatusCode, Is.EqualTo(HttpStatusCode.OK));

            //別の要求 (検証の値が違う) に付け替えても通らない
            form["consent_token"] = token;
            form["code_challenge"] = Pkce().Challenge;
            Assert.That((await SendAsync(HttpMethod.Post, "connect/authorize", new FormUrlEncodedContent(form))).StatusCode, Is.EqualTo(HttpStatusCode.OK));

            //別のユーザーの同意のトークンも通らない
            form["code_challenge"] = challenge;
            await SendAsync(HttpMethod.Get, "test-login?user=u2");
            Assert.That((await SendAsync(HttpMethod.Post, "connect/authorize", new FormUrlEncodedContent(form))).StatusCode, Is.EqualTo(HttpStatusCode.OK));

            //「許可しない」は戻り先へエラーで返る
            var page2 = await SendAsync(HttpMethod.Get, AuthorizeUrl(clientId, challenge));
            var form2 = HiddenInputs(await page2.Content.ReadAsStringAsync());
            form2["consent_decision"] = "deny";
            var denied = await SendAsync(HttpMethod.Post, "connect/authorize", new FormUrlEncodedContent(form2));
            Assert.That(denied.StatusCode, Is.EqualTo(HttpStatusCode.Redirect));
            Assert.That(denied.Headers.Location!.Query, Does.Contain("error=access_denied").And.Not.Contain("code="));
        }

        [Test]
        public async Task 発行した後にセッションの印が変わるとアクセストークンもリフレッシュトークンも使えない()
        {
            await WithUserTableAsync(async db =>
            {
                var clientId = await RegisterAsync();
                //ログインの印は "stamp-1" (テスト用のログインの口が "stamp-" + ユーザー Id を積む)
                await SendAsync(HttpMethod.Get, "test-login?user=1");
                var (verifier, challenge) = Pkce();
                var code = await AuthorizeAsync(clientId, challenge);
                var token = await JsonAsync(await CodeTokenAsync(clientId, code, verifier));
                var accessToken = token.GetProperty("access_token").GetString()!;
                var refreshToken = token.GetProperty("refresh_token").GetString()!;
                _cookie = null;
                Assert.That((await SendAsync(HttpMethod.Get, "mcp", bearer: accessToken)).StatusCode, Is.EqualTo(HttpStatusCode.OK));

                //同意した後・コードを交換する前に失効したら、コードも使えない
                await SendAsync(HttpMethod.Get, "test-login?user=1");
                var (verifier2, challenge2) = Pkce();
                var code2 = await AuthorizeAsync(clientId, challenge2);

                //パスワード変更・管理者による失効 = 印が変わる
                await db.ExecuteAsync("Main", "UPDATE app_users SET session_stamp = 'stamp-changed' WHERE id = 1", new());

                Assert.That((await SendAsync(HttpMethod.Get, "mcp", bearer: accessToken)).StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
                var refreshed = await TokenAsync(new() { ["grant_type"] = "refresh_token", ["refresh_token"] = refreshToken, ["client_id"] = clientId });
                Assert.That((await JsonAsync(refreshed)).GetProperty("error").GetString(), Is.EqualTo("invalid_grant"));
                Assert.That((await JsonAsync(await CodeTokenAsync(clientId, code2, verifier2))).GetProperty("error").GetString(), Is.EqualTo("invalid_grant"));
            });
        }

        [Test]
        public async Task ほかの口を宛先にした認可要求は断り宛先を書いた要求は通る()
        {
            var clientId = await RegisterAsync();
            await SendAsync(HttpMethod.Get, "test-login?user=u1");
            var (_, challenge) = Pkce();

            var same = await SendAsync(HttpMethod.Get, AuthorizeUrl(clientId, challenge, resource: "https://localhost/mcp"));
            Assert.That(same.StatusCode, Is.EqualTo(HttpStatusCode.OK), await same.Content.ReadAsStringAsync());
            var other = await SendAsync(HttpMethod.Get, AuthorizeUrl(clientId, challenge, resource: "https://other.test/mcp"));
            Assert.That(other.StatusCode, Is.Not.EqualTo(HttpStatusCode.OK));

            //トークンの要求でも同じ
            var (verifier, challenge2) = Pkce();
            var code = await AuthorizeAsync(clientId, challenge2);
            var wrong = await TokenAsync(new()
            {
                ["grant_type"] = "authorization_code", ["code"] = code, ["redirect_uri"] = Callback, ["client_id"] = clientId, ["code_verifier"] = verifier, ["resource"] = "https://other.test/mcp",
            });
            Assert.That((await JsonAsync(wrong)).GetProperty("error").GetString(), Is.EqualTo("invalid_target"));
            var (verifier3, challenge3) = Pkce();
            var code3 = await AuthorizeAsync(clientId, challenge3);
            var right = await TokenAsync(new()
            {
                ["grant_type"] = "authorization_code", ["code"] = code3, ["redirect_uri"] = Callback, ["client_id"] = clientId, ["code_verifier"] = verifier3, ["resource"] = "https://localhost/mcp",
            });
            var accessToken = (await JsonAsync(right)).GetProperty("access_token").GetString()!;
            Assert.That((await SendAsync(HttpMethod.Get, "mcp", bearer: accessToken)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        }
    }
}
