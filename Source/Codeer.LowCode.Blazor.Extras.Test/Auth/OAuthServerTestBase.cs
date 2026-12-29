using Codeer.LowCode.Blazor.DbAccess;
using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.Extras.Designs;
using Codeer.LowCode.Blazor.Extras.Server.Auth;
using Codeer.LowCode.Blazor.Extras.Server.Auth.OAuth;
using Codeer.LowCode.Blazor.Extras.Server.Jobs;
using Codeer.LowCode.Blazor.Extras.Test.Harness;
using Codeer.LowCode.Blazor.Repository.Design;
using Codeer.LowCode.Blazor.SystemSettings;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Codeer.LowCode.Blazor.Extras.Test.Auth
{
    /// <summary>OAuthServer を TestServer で動かす土台。守る口は /mcp (種類 Mcp) と /api/v1 (種類 Rest)。どちらにも読む口 (GET) と書く口 (POST) がある。</summary>
    public abstract class OAuthServerTestBase
    {
        protected const string Callback = "https://client.test/callback";
        protected const string EarlyHeader = "X-Early-User";

        protected WebApplication _app = null!;
        HttpClient _http = null!;
        //Cookie は自分で持ち回る (TestServer の HttpClient は Cookie を覚えない)
        protected string? _cookie;
        //セッションの印を照合するユーザーの表 (null = 契約なし = 照合しない)
        protected LoginAccountStore? _accounts;
        //人ごとの許可 (null = 許可のフィールドが無いアプリ)
        protected Func<ApiAccessStore?>? _apiAccess;
        //AddOAuthServer に人ごとの許可を渡さない (次の起動から)
        protected bool _omitsApiAccess;
        protected readonly ShiftedTimeProvider _time = new();
        protected FailableCache _cache = null!;
        IDataProtectionProvider _protection = null!;

        protected sealed class ShiftedTimeProvider : TimeProvider
        {
            public TimeSpan Offset;
            public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + Offset;
        }

        //読み書きを失敗させられるキャッシュ
        protected sealed class FailableCache : IDistributedCache
        {
            readonly MemoryDistributedCache _inner = new(Options.Create(new MemoryDistributedCacheOptions()));
            public bool FailRead;
            public bool FailWrite;
            IDistributedCache Reader => FailRead ? throw new IOException("cache read") : _inner;
            IDistributedCache Writer => FailWrite ? throw new IOException("cache write") : _inner;
            public byte[]? Get(string key) => Reader.Get(key);
            public Task<byte[]?> GetAsync(string key, CancellationToken token = default) => Reader.GetAsync(key, token);
            public void Refresh(string key) => Reader.Refresh(key);
            public Task RefreshAsync(string key, CancellationToken token = default) => Reader.RefreshAsync(key, token);
            public void Remove(string key) => Writer.Remove(key);
            public Task RemoveAsync(string key, CancellationToken token = default) => Writer.RemoveAsync(key, token);
            public void Set(string key, byte[] value, DistributedCacheEntryOptions options) => Writer.Set(key, value, options);
            public Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions options, CancellationToken token = default) => Writer.SetAsync(key, value, options, token);
        }

        protected virtual OAuthServerSettings CreateSettings() => new() { RedirectUris = [Callback] };
        protected virtual OAuthResource[] CreateResources() => [new("/mcp", OAuthResourceKind.Mcp), new("/api/v1", OAuthResourceKind.Rest)];
        protected virtual ServiceAccount[] CreateServiceAccounts() => [];

        [SetUp]
        public async Task SetUp()
        {
            _cookie = null;
            _accounts = null;
            _apiAccess = null;
            _omitsApiAccess = false;
            _time.Offset = TimeSpan.Zero;
            _cache = new FailableCache();
            _protection = new EphemeralDataProtectionProvider();
            await StartAsync(CreateSettings());
        }

        //サーバーを (別の設定で) 起動し直す。鍵と共有のキャッシュは同じまま = 発行済みのトークンは残る
        protected async Task RestartAsync(OAuthServerSettings settings, OAuthResource[]? resources = null)
        {
            await TearDown();
            await StartAsync(settings, resources);
        }

        async Task StartAsync(OAuthServerSettings settings, OAuthResource[]? resources = null)
        {
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Logging.ClearProviders();
            builder.Services.AddSingleton<IDistributedCache>(_cache);
            builder.Services.AddSingleton<TimeProvider>(_time);
            builder.Services.AddSingleton(_protection);
            builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
                .AddCookie(o => o.Events.OnRedirectToLogin = c => { c.Response.StatusCode = 401; return Task.CompletedTask; })
                .AddOAuthServer(settings, resources ?? CreateResources(), _ => _accounts, CreateServiceAccounts(), _omitsApiAccess ? null : _ => _apiAccess?.Invoke());
            builder.Services.AddRouting();
            _app = builder.Build();
            _app.UseRouting();
            //監査ログのミドルウェアと同じく、認証のミドルウェアより前にトークンのユーザーを解決する
            _app.Use(async (ctx, next) =>
            {
                if (ctx.Request.Headers.ContainsKey(EarlyHeader))
                {
                    var early = await ctx.AuthenticateAsync(OAuthServer.AuthenticationScheme);
                    ctx.Response.Headers[EarlyHeader] = early.Succeeded ? LoginPrincipal.GetUserId(early.Principal) : "none";
                }
                await next();
            });
            _app.UseAuthentication();
            _app.UseAuthorization();
            _app.MapGet("/test-login", async (HttpContext ctx, string user) =>
                await ctx.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, LoginPrincipal.Create(user, "名前 " + user, sessionStamp: "stamp-" + user)));
            _app.MapOAuthServer();
            RequestDelegate user = ctx => ctx.Response.WriteAsync($"{LoginPrincipal.GetUserId(ctx.User)}|{LoginPrincipal.GetDisplayName(ctx.User)}|{LoginPrincipal.GetSessionStamp(ctx.User)}|{OAuthServer.GetClient(ctx.User)}");
            _app.MapGet("/mcp", user).RequireAuthorization(OAuthServer.ReadPolicy);
            _app.MapPost("/mcp", user).RequireAuthorization(OAuthServer.WritePolicy);
            _app.MapGet("/api/v1/records", user).RequireAuthorization(OAuthServer.ReadPolicy);
            _app.MapPost("/api/v1/records", user).RequireAuthorization(OAuthServer.WritePolicy);
            //守る口の外なのにポリシーだけ付けた口 (名前が前方一致するだけのもの)
            _app.MapGet("/api/v10", user).RequireAuthorization(OAuthServer.ReadPolicy);
            //スコープ以外の理由で断る口
            _app.MapGet("/api/v1/other", user).RequireAuthorization(OAuthServer.ReadPolicy).RequireAuthorization(p => p.RequireAssertion(_ => false));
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

        //印の列と停止の列を持つユーザーの表。1 = taro (印あり)、2 = batch (印なし)
        protected async Task WithUserTableAsync(Func<DbAccessor, Task> test)
        {
            const string ds = "Main";
            DbAccessor.ClearTableDefinitionCache();
            var dbFile = Path.Combine(Path.GetTempPath(), $"oauthserver_test_{Guid.NewGuid():N}.db");
            await using var db = new DbAccessor([new DataSource { Name = ds, DataSourceType = DataSourceType.SQLite, ConnectionString = $"Data Source={dbFile}" }]);
            try
            {
                await db.ExecuteAsync(ds, "CREATE TABLE app_users (id INTEGER PRIMARY KEY, user_name TEXT, session_stamp TEXT, is_active INTEGER)", new());
                await db.ExecuteAsync(ds, "INSERT INTO app_users VALUES (1, 'taro', 'stamp-1', 1), (2, 'batch', NULL, 1)", new());
                var design = new DesignData();
                design.AppSettings.CurrentUserModuleDesignName = "AppUser";
                var user = new ModuleDesign { Name = "AppUser", DataSourceName = ds, DbTable = "app_users" };
                user.Fields.Add(new IdFieldDesign { Name = "Id", DbColumn = "id" });
                user.Fields.Add(new TextFieldDesign { Name = "UserName", DbColumn = "user_name" });
                user.Fields.Add(new BooleanFieldDesign { Name = "IsActive", DbColumn = "is_active" });
                user.Fields.Add(new LoginAccountContractFieldDesign { Name = "LoginAccount", LoginName = "UserName", IsActive = "IsActive", DbColumnSessionStamp = "session_stamp" });
                design.AddModule(user);
                _accounts = LoginAccountStore.Create(design, db);
                Assert.That(_accounts!.HasSessionStamp, Is.True);
                await test(db);
            }
            finally
            {
                _accounts = null;
                await db.DisposeAsync();
                SqliteTestDb.Delete(dbFile);
            }
        }

        protected async Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, HttpContent? content = null, string? bearer = null, string? basic = null, bool early = false)
        {
            var request = new HttpRequestMessage(method, url) { Content = content };
            if (early) request.Headers.Add(EarlyHeader, "1");
            if (_cookie != null) request.Headers.Add("Cookie", _cookie);
            if (bearer != null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
            if (basic != null) request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.ASCII.GetBytes(basic)));
            var response = await _http.SendAsync(request);
            if (response.Headers.TryGetValues("Set-Cookie", out var cookies))
                _cookie = string.Join("; ", cookies.Select(c => c.Split(';')[0]));
            return response;
        }

        protected static async Task<JsonElement> JsonAsync(HttpResponseMessage response)
            => JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();

        protected async Task<string> RegisterAsync(string redirectUri = Callback, string name = "Test Client")
        {
            var response = await SendAsync(HttpMethod.Post, "connect/register",
                new StringContent(JsonSerializer.Serialize(new { client_name = name, redirect_uris = new[] { redirectUri } }), Encoding.UTF8, "application/json"));
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Created), await response.Content.ReadAsStringAsync());
            return (await JsonAsync(response)).GetProperty("client_id").GetString()!;
        }

        protected static (string Verifier, string Challenge) Pkce()
        {
            var verifier = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            var challenge = Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            return (verifier, challenge);
        }

        protected static string AuthorizeUrl(string clientId, string challenge, string redirectUri = Callback, string? resource = null, string? scope = "data.read")
            => $"connect/authorize?response_type=code&client_id={Uri.EscapeDataString(clientId)}&redirect_uri={Uri.EscapeDataString(redirectUri)}"
               + $"&code_challenge={challenge}&code_challenge_method=S256&state=xyz"
               + (scope == null ? string.Empty : $"&scope={Uri.EscapeDataString(scope)}")
               + (resource == null ? string.Empty : $"&resource={Uri.EscapeDataString(resource)}");

        //同意画面の隠し項目 (元の要求 + 同意のトークン)
        protected static Dictionary<string, string> HiddenInputs(string html)
            => Regex.Matches(html, "<input type=\"hidden\" name=\"([^\"]*)\" value=\"([^\"]*)\">")
                .ToDictionary(m => WebUtility.HtmlDecode(m.Groups[1].Value), m => WebUtility.HtmlDecode(m.Groups[2].Value));

        //ログイン済みで認可要求 → 同意画面 → 許可 → 戻り先に付いた認可コード
        protected async Task<string> AuthorizeAsync(string clientId, string challenge, string redirectUri = Callback, string? resource = null, string? scope = "data.read")
        {
            var page = await SendAsync(HttpMethod.Get, AuthorizeUrl(clientId, challenge, redirectUri, resource, scope));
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

        protected Task<HttpResponseMessage> TokenAsync(Dictionary<string, string> form, string? basic = null)
            => SendAsync(HttpMethod.Post, "connect/token", new FormUrlEncodedContent(form), basic: basic);

        protected Task<HttpResponseMessage> RefreshAsync(string clientId, string refreshToken)
            => TokenAsync(new() { ["grant_type"] = "refresh_token", ["refresh_token"] = refreshToken, ["client_id"] = clientId });

        protected static async Task AssertErrorAsync(HttpResponseMessage response, string error)
        {
            var body = await response.Content.ReadAsStringAsync();
            Assert.That(response.StatusCode, Is.EqualTo(error == "invalid_client" ? HttpStatusCode.Unauthorized : HttpStatusCode.BadRequest), body);
            Assert.That(JsonDocument.Parse(body).RootElement.GetProperty("error").GetString(), Is.EqualTo(error), body);
        }

        //自分で登録したクライアントで、ログイン済みのユーザーのトークンを取る
        protected async Task<(string ClientId, string AccessToken, string RefreshToken)> GetTokensAsync(string user = "u1", string? resource = null, string? scope = "data.read")
        {
            var clientId = await RegisterAsync();
            await SendAsync(HttpMethod.Get, "test-login?user=" + user);
            var (verifier, challenge) = Pkce();
            var code = await AuthorizeAsync(clientId, challenge, resource: resource, scope: scope);
            var token = await JsonAsync(await CodeTokenAsync(clientId, code, verifier));
            _cookie = null;
            return (clientId, token.GetProperty("access_token").GetString()!, token.GetProperty("refresh_token").GetString()!);
        }

        protected async Task<HttpStatusCode> CallAsync(string accessToken, string path = "mcp", HttpMethod? method = null)
            => (await SendAsync(method ?? HttpMethod.Get, path, bearer: accessToken)).StatusCode;

        protected Task<HttpResponseMessage> CodeTokenAsync(string clientId, string code, string verifier, string redirectUri = Callback)
            => TokenAsync(new()
            {
                ["grant_type"] = "authorization_code", ["code"] = code, ["redirect_uri"] = redirectUri, ["client_id"] = clientId, ["code_verifier"] = verifier,
            });
    }
}
