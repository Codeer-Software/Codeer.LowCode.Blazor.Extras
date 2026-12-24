using Codeer.LowCode.Blazor.DbAccess;
using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.Extras.Designs;
using Codeer.LowCode.Blazor.Extras.Server.Auth;
using Codeer.LowCode.Blazor.Extras.Test.Harness;
using Codeer.LowCode.Blazor.Repository.Design;
using Codeer.LowCode.Blazor.SystemSettings;
using Codeer.LowCode.Blazor.Extras.Server.Auth.OAuth;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Codeer.LowCode.Blazor.Extras.Test.Auth
{
    /// <summary>
    /// OAuthServer (アプリに組み込む認可サーバー) を TestServer で通す: 守る口の 401 → メタデータ → クライアントの登録 → 認可 (ログイン・同意) → トークン → 守る口。
    /// </summary>
    public class OAuthServerFlowTest
    {
        const string Callback = "https://client.test/callback";

        WebApplication _app = null!;
        HttpClient _http = null!;
        //Cookie は自分で持ち回る (TestServer の HttpClient は Cookie を覚えない)
        string? _cookie;
        //セッションの印を照合するユーザーの表 (null = 契約なし = 照合しない)
        LoginAccountStore? _accounts;

        [SetUp]
        public async Task SetUp()
        {
            _cookie = null;
            _accounts = null;
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Logging.ClearProviders();
            builder.Services.AddDistributedMemoryCache();
            builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
                .AddCookie(o => o.Events.OnRedirectToLogin = c => { c.Response.StatusCode = 401; return Task.CompletedTask; })
                .AddOAuthServer(new OAuthServerSettings { RedirectUris = [Callback] }, _ => _accounts);
            builder.Services.AddRouting();
            _app = builder.Build();
            _app.UseRouting();
            _app.UseAuthentication();
            _app.UseAuthorization();
            _app.MapGet("/test-login", async (HttpContext ctx, string user) =>
                await ctx.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, LoginPrincipal.Create(user, "名前 " + user, sessionStamp: "stamp-" + user)));
            _app.MapOAuthServer();
            _app.MapGet("/mcp", (HttpContext ctx) => $"{LoginPrincipal.GetUserId(ctx.User)}|{LoginPrincipal.GetDisplayName(ctx.User)}|{LoginPrincipal.GetSessionStamp(ctx.User)}")
                .RequireAuthorization(OAuthServer.AuthorizationPolicy);
            //Cookie で守る口 (アクセストークンでは入れないこと)
            _app.MapGet("/api/cookie-only", () => "ok").RequireAuthorization();
            await _app.StartAsync();
            _http = _app.GetTestServer().CreateClient();
            _http.BaseAddress = new Uri("https://localhost/");
        }

        [TearDown]
        public async Task TearDown()
        {
            _http.Dispose();
            await _app.DisposeAsync();
        }

        async Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, HttpContent? content = null, string? bearer = null)
        {
            var request = new HttpRequestMessage(method, url) { Content = content };
            if (_cookie != null) request.Headers.Add("Cookie", _cookie);
            if (bearer != null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
            var response = await _http.SendAsync(request);
            if (response.Headers.TryGetValues("Set-Cookie", out var cookies))
                _cookie = string.Join("; ", cookies.Select(c => c.Split(';')[0]));
            return response;
        }

        static async Task<JsonElement> JsonAsync(HttpResponseMessage response)
            => JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();

        async Task<string> RegisterAsync(string redirectUri = Callback, string name = "Test Client")
        {
            var response = await SendAsync(HttpMethod.Post, "connect/register",
                new StringContent(JsonSerializer.Serialize(new { client_name = name, redirect_uris = new[] { redirectUri } }), Encoding.UTF8, "application/json"));
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Created), await response.Content.ReadAsStringAsync());
            return (await JsonAsync(response)).GetProperty("client_id").GetString()!;
        }

        static (string Verifier, string Challenge) Pkce()
        {
            var verifier = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            var challenge = Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            return (verifier, challenge);
        }

        static string AuthorizeUrl(string clientId, string challenge, string redirectUri = Callback, string? resource = null)
            => $"connect/authorize?response_type=code&client_id={Uri.EscapeDataString(clientId)}&redirect_uri={Uri.EscapeDataString(redirectUri)}"
               + $"&code_challenge={challenge}&code_challenge_method=S256&state=xyz&scope=data.read"
               + (resource == null ? string.Empty : $"&resource={Uri.EscapeDataString(resource)}");

        //同意画面の隠し項目 (元の要求 + 同意のトークン)
        static Dictionary<string, string> HiddenInputs(string html)
            => Regex.Matches(html, "<input type=\"hidden\" name=\"([^\"]*)\" value=\"([^\"]*)\">")
                .ToDictionary(m => WebUtility.HtmlDecode(m.Groups[1].Value), m => WebUtility.HtmlDecode(m.Groups[2].Value));

        //ログイン済みで認可要求 → 同意画面 → 許可 → 戻り先に付いた認可コード
        async Task<string> AuthorizeAsync(string clientId, string challenge, string redirectUri = Callback)
        {
            var page = await SendAsync(HttpMethod.Get, AuthorizeUrl(clientId, challenge, redirectUri));
            Assert.That(page.StatusCode, Is.EqualTo(HttpStatusCode.OK), await page.Content.ReadAsStringAsync());
            var form = HiddenInputs(await page.Content.ReadAsStringAsync());
            form["consent_decision"] = "allow";
            var allowed = await SendAsync(HttpMethod.Post, "connect/authorize", new FormUrlEncodedContent(form));
            Assert.That(allowed.StatusCode, Is.EqualTo(HttpStatusCode.Redirect), await allowed.Content.ReadAsStringAsync());
            var location = allowed.Headers.Location!;
            Assert.That(location.GetLeftPart(UriPartial.Path), Is.EqualTo(new Uri(redirectUri).GetLeftPart(UriPartial.Path)));
            var query = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(location.Query);
            Assert.That(query["state"].ToString(), Is.EqualTo("xyz"));
            return query["code"].ToString();
        }

        Task<HttpResponseMessage> TokenAsync(Dictionary<string, string> form)
            => SendAsync(HttpMethod.Post, "connect/token", new FormUrlEncodedContent(form));

        Task<HttpResponseMessage> CodeTokenAsync(string clientId, string code, string verifier, string redirectUri = Callback)
            => TokenAsync(new()
            {
                ["grant_type"] = "authorization_code", ["code"] = code, ["redirect_uri"] = redirectUri, ["client_id"] = clientId, ["code_verifier"] = verifier,
            });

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
            Assert.That(await called.Content.ReadAsStringAsync(), Is.EqualTo("u1|名前 u1|stamp-u1"));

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
            //認めた戻り先と一緒でも 1 つでも認めていないものがあれば登録できない
            var mixed = await SendAsync(HttpMethod.Post, "connect/register",
                new StringContent(JsonSerializer.Serialize(new { redirect_uris = new[] { Callback, "https://evil.test/callback" } }), Encoding.UTF8, "application/json"));
            Assert.That(mixed.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));

            var clientId = await RegisterAsync();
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
            const string ds = "Main";
            DbAccessor.ClearTableDefinitionCache();
            var dbFile = Path.Combine(Path.GetTempPath(), $"oauthserver_test_{Guid.NewGuid():N}.db");
            await using var db = new DbAccessor([new DataSource { Name = ds, DataSourceType = DataSourceType.SQLite, ConnectionString = $"Data Source={dbFile}" }]);
            try
            {
                await db.ExecuteAsync(ds, "CREATE TABLE app_users (id INTEGER PRIMARY KEY, user_name TEXT, session_stamp TEXT)", new());
                await db.ExecuteAsync(ds, "INSERT INTO app_users VALUES (1, 'taro', 'stamp-1')", new());
                var design = new DesignData();
                design.AppSettings.CurrentUserModuleDesignName = "AppUser";
                var user = new ModuleDesign { Name = "AppUser", DataSourceName = ds, DbTable = "app_users" };
                user.Fields.Add(new IdFieldDesign { Name = "Id", DbColumn = "id" });
                user.Fields.Add(new TextFieldDesign { Name = "UserName", DbColumn = "user_name" });
                user.Fields.Add(new LoginAccountContractFieldDesign { Name = "LoginAccount", LoginName = "UserName", DbColumnSessionStamp = "session_stamp" });
                design.AddModule(user);
                _accounts = LoginAccountStore.Create(design, db);
                Assert.That(_accounts!.HasSessionStamp, Is.True);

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
                await db.ExecuteAsync(ds, "UPDATE app_users SET session_stamp = 'stamp-changed' WHERE id = 1", new());

                Assert.That((await SendAsync(HttpMethod.Get, "mcp", bearer: accessToken)).StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
                var refreshed = await TokenAsync(new() { ["grant_type"] = "refresh_token", ["refresh_token"] = refreshToken, ["client_id"] = clientId });
                Assert.That((await JsonAsync(refreshed)).GetProperty("error").GetString(), Is.EqualTo("invalid_grant"));
                Assert.That((await JsonAsync(await CodeTokenAsync(clientId, code2, verifier2))).GetProperty("error").GetString(), Is.EqualTo("invalid_grant"));
            }
            finally
            {
                _accounts = null;
                await db.DisposeAsync();
                SqliteTestDb.Delete(dbFile);
            }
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
