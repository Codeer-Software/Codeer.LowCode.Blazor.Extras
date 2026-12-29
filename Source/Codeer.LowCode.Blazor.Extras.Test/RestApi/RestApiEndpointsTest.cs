using Codeer.LowCode.Blazor.Extras.Server.AuditLog;
using Codeer.LowCode.Blazor.Extras.Server.Auth.OAuth;
using Codeer.LowCode.Blazor.Extras.Server.RestApi;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Codeer.LowCode.Blazor.Extras.Test.RestApi
{
    /// <summary>
    /// レコード API の口 (<see cref="RestApiEndpoints.MapRestApi"/>)。ルート・認可のポリシー・監査の分類と名前、無い口の 404 を、実際の HTTP の要求で確かめる。
    /// 認証は X-User (ユーザー) と X-Scopes (スコープ) のヘッダーで代える (アクセストークンとスコープの判定そのものは OAuthServer のテスト)。
    /// </summary>
    public class RestApiEndpointsTest : RestApiTestBase
    {
        sealed class HeaderAuthHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
            : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
        {
            protected override Task<AuthenticateResult> HandleAuthenticateAsync()
            {
                var user = Request.Headers["X-User"].ToString();
                if (user.Length == 0) return Task.FromResult(AuthenticateResult.NoResult());
                var claims = Request.Headers["X-Scopes"].ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(e => new Claim("test-scope", e))
                    .Append(new Claim(ClaimTypes.NameIdentifier, user));
                return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(claims, Scheme.Name)), Scheme.Name)));
            }
        }

        WebApplication _app = null!;

        [SetUp]
        public async Task SetUp()
        {
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Logging.ClearProviders();
            builder.Services.AddDataProtection();
            builder.Services.AddAuthentication().AddScheme<AuthenticationSchemeOptions, HeaderAuthHandler>(OAuthServer.AuthenticationScheme, null);
            builder.Services.AddAuthorizationBuilder()
                .AddPolicy(OAuthServer.ReadPolicy, p => p.AddAuthenticationSchemes(OAuthServer.AuthenticationScheme).RequireClaim("test-scope", OAuthScopes.DataRead))
                .AddPolicy(OAuthServer.WritePolicy, p => p.AddAuthenticationSchemes(OAuthServer.AuthenticationScheme).RequireClaim("test-scope", OAuthScopes.DataWrite));
            builder.Services.AddAuditLog(new AuditLogSettings { Enabled = true }, [Audit]);

            _app = builder.Build();
            _app.UseRouting();
            _app.UseAuditLog();
            _app.UseAuthentication();
            _app.UseAuthorization();
            _app.MapRestApi("/api/v1", http =>
            {
                UserId = http.User.FindFirstValue(ClaimTypes.NameIdentifier)!;
                var files = OpenFiles();
                return new RestApiService(OpenIO(files), files, Design, Options);
            });
            //ホストの既定の応答 (画面)
            _app.MapFallback(() => "screen");
            await _app.StartAsync();
            Audit.Events.Clear();
        }

        [TearDown]
        public async Task TearDown()
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
        }

        async Task<HttpResponseMessage> SendAsync(string method, string path, string? user = "2", string scopes = "data.read data.write", object? body = null)
        {
            var request = new HttpRequestMessage(new HttpMethod(method), path);
            if (user != null) request.Headers.Add("X-User", user);
            request.Headers.Add("X-Scopes", scopes);
            if (body != null) request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
            return await _app.GetTestClient().SendAsync(request);
        }

        static async Task<JsonElement> JsonAsync(HttpResponseMessage response) => JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

        //API のパスの下の口の全部 (無い口の 404 を除く)
        List<RouteEndpoint> Mapped() => ((IEndpointRouteBuilder)_app).DataSources.SelectMany(e => e.Endpoints).OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText!.StartsWith("/api/v1") && !e.RoutePattern.RawText.EndsWith("{**path}")).ToList();

        [Test]
        public void 口の一覧と認可のポリシーと監査の分類()
        {
            Assert.That(Mapped(), Is.Not.Empty);
            var endpoints = Mapped()
                .Select(e => string.Join(" ", e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods.Single(), e.RoutePattern.RawText,
                    string.Join(",", e.Metadata.GetOrderedMetadata<IAuthorizeData>().Select(x => x.Policy)),
                    e.Metadata.GetMetadata<AuditAttribute>()?.Category, e.Metadata.GetMetadata<AuditActionName>()?.Name));
            Assert.That(endpoints, Is.EquivalentTo(new[]
            {
                "GET /api/v1/me OAuthRead DataRead RestApi.Me",
                "GET /api/v1/modules OAuthRead DataRead RestApi.Modules",
                "GET /api/v1/modules/{module} OAuthRead DataRead RestApi.Module",
                "GET /api/v1/openapi.json OAuthRead DataRead RestApi.OpenApi",
                "GET /api/v1/records/{module} OAuthRead DataRead RestApi.List",
                "POST /api/v1/records/{module}/query OAuthRead DataRead RestApi.Query",
                "POST /api/v1/records/{module}/aggregate OAuthRead DataRead RestApi.Aggregate",
                "GET /api/v1/records/{module}/{id} OAuthRead DataRead RestApi.Get",
                "GET /api/v1/records/{module}/{id}/files/{field} OAuthRead Export RestApi.DownloadFile",
                "POST /api/v1/records/{module} OAuthWrite DataWrite RestApi.Create",
                "PATCH /api/v1/records/{module}/{id} OAuthWrite DataWrite RestApi.Update",
                "PUT /api/v1/records/{module}/by/{field}/{value} OAuthWrite DataWrite RestApi.Upsert",
                "DELETE /api/v1/records/{module}/{id} OAuthWrite DataWrite RestApi.Delete",
                "POST /api/v1/batch OAuthWrite DataWrite RestApi.Batch",
                "POST /api/v1/records/{module}/files/{field} OAuthWrite DataWrite RestApi.UploadFile",
            }));
        }

        [Test]
        public async Task 口の全部が文書のパスにある()
        {
            var paths = (await JsonAsync(await SendAsync("GET", "/api/v1/openapi.json?modules=Order", user: "9"))).GetProperty("paths").EnumerateObject()
                .SelectMany(path => path.Value.EnumerateObject().Select(method => $"{method.Name.ToUpperInvariant()} {path.Name}")).ToList();
            //文書は、レコードの口をモジュールごと・添付の項目ごとのパスで書く
            var mapped = Mapped()
                .Select(e => $"{e.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods.Single()} {e.RoutePattern.RawText!["/api/v1".Length..]}").ToList();
            var forModule = mapped.Select(e => e.Replace("{module}", "Order").Replace("/files/{field}", "/files/File")).ToList();
            Assert.That(paths.Except(mapped).Except(forModule), Is.Empty, "文書にあって口が無い");
            Assert.That(mapped.Where((e, i) => !paths.Contains(e) && !paths.Contains(forModule[i])), Is.Empty, "口があって文書に無い");
        }

        [Test]
        public async Task 読む口は要求をそのユーザーの権限で処理して監査ログに残す()
        {
            var response = await SendAsync("GET", "/api/v1/records/Customer?limit=1", scopes: "data.read");
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That((await JsonAsync(response)).GetProperty("records").GetArrayLength(), Is.EqualTo(1));
            var log = Audit.Events.Single();
            Assert.That((log.Action, log.Category, log.Result, log.UserId), Is.EqualTo(("RestApi.List", AuditCategory.DataRead, AuditResult.Success, "2")));

            //Order を読めないユーザー
            Assert.That((await SendAsync("GET", "/api/v1/records/Order", user: "1")).StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        }

        [Test]
        public async Task 書く口は書くスコープが無ければ処理の前に断る()
        {
            var body = new { fields = new { Name = "新しい客" } };
            var count = await ScalarAsync("select count(*) from Customers");
            var denied = await SendAsync("POST", "/api/v1/records/Customer", scopes: "data.read", body: body);
            Assert.That(denied.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(await ScalarAsync("select count(*) from Customers"), Is.EqualTo(count));
            Assert.That(Audit.Events.Select(e => (e.Action, e.Result)), Is.EqualTo(new[] { ("RestApi.Create", AuditResult.Attempt), ("RestApi.Create", AuditResult.Denied) }));

            Audit.Events.Clear();
            var created = await SendAsync("POST", "/api/v1/records/Customer", body: body);
            Assert.That(created.StatusCode, Is.EqualTo(HttpStatusCode.Created));
            var id = (await JsonAsync(created)).GetProperty("id").GetString();
            Assert.That(created.Headers.Location?.OriginalString, Is.EqualTo("/api/v1/records/Customer/" + id));
            Assert.That(Audit.Events.Select(e => (e.Action, e.Category, e.Result)), Is.EqualTo(new[]
            {
                ("RestApi.Create", AuditCategory.DataWrite, AuditResult.Attempt), ("RestApi.Create", AuditCategory.DataWrite, AuditResult.Success),
            }));

            //読むスコープだけでは、ほかの書く口も通らない
            foreach (var (method, path) in new[] { ("PATCH", $"/api/v1/records/Customer/{id}"), ("PUT", "/api/v1/records/Customer/by/Name/x"), ("DELETE", $"/api/v1/records/Customer/{id}"), ("POST", "/api/v1/batch"), ("POST", "/api/v1/records/Customer/files/Name") })
                Assert.That((await SendAsync(method, path, scopes: "data.read", body: body)).StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), $"{method} {path}");
            //書くスコープだけでは読めない
            Assert.That((await SendAsync("GET", $"/api/v1/records/Customer/{id}", scopes: "data.write")).StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That((await SendAsync("DELETE", $"/api/v1/records/Customer/{id}", scopes: "data.write")).StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
        }

        [Test]
        public async Task 認証の無い要求は断る()
        {
            Assert.That((await SendAsync("GET", "/api/v1/me", user: null)).StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That((await SendAsync("POST", "/api/v1/batch", user: null)).StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        }

        [Test]
        public async Task 無い口にはホストの既定の応答ではなく404を返す()
        {
            foreach (var (method, path) in new[] { ("GET", "/api/v1"), ("GET", "/api/v1/unknown"), ("GET", "/api/v1/records"), ("DELETE", "/api/v1/me"), ("GET", "/api/v1/records/Customer/1/files/Name/more") })
            {
                var response = await SendAsync(method, path, user: null);
                Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), $"{method} {path}");
                Assert.That(response.Content.Headers.ContentType?.MediaType, Is.EqualTo("application/problem+json"));
                Assert.That((await JsonAsync(response)).GetProperty("code").GetString(), Is.EqualTo("not_found"));
            }
            Assert.That(Audit.Events, Is.Empty);
            //口の外はホストのまま
            Assert.That(await (await SendAsync("GET", "/api/v10/me")).Content.ReadAsStringAsync(), Is.EqualTo("screen"));
        }

        [Test]
        public async Task 返した口の全部にホストの決まりを足せる()
        {
            await TearDown();
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Logging.ClearProviders();
            builder.Services.AddAuthentication().AddScheme<AuthenticationSchemeOptions, HeaderAuthHandler>(OAuthServer.AuthenticationScheme, null);
            builder.Services.AddAuthorizationBuilder()
                .AddPolicy(OAuthServer.ReadPolicy, p => p.AddAuthenticationSchemes(OAuthServer.AuthenticationScheme).RequireClaim("test-scope", OAuthScopes.DataRead))
                .AddPolicy(OAuthServer.WritePolicy, p => p.AddAuthenticationSchemes(OAuthServer.AuthenticationScheme).RequireClaim("test-scope", OAuthScopes.DataWrite));
            _app = builder.Build();
            _app.UseRouting();
            _app.UseAuthentication();
            _app.UseAuthorization();
            _app.MapRestApi("/api/v1", _ => throw new InvalidOperationException()).RequireAuthorization(p => p.RequireAssertion(_ => false));
            await _app.StartAsync();
            Assert.That((await SendAsync("GET", "/api/v1/me")).StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            //無い口の 404 には当たらない
            Assert.That((await SendAsync("GET", "/api/v1/unknown", user: null)).StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        }
    }
}
