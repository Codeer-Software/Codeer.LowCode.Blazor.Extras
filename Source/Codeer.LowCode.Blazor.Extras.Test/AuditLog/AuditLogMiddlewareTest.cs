using Codeer.LowCode.Blazor;
using Codeer.LowCode.Blazor.Extras.Server.AuditLog;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;

namespace Codeer.LowCode.Blazor.Extras.Test.AuditLog
{
    /// <summary>ミドルウェアのテスト用 API (MVC が見つけられるようトップレベルに置く)。</summary>
    [ApiController, Route("api/probe")]
    public class AuditProbeController : ControllerBase
    {
        public static int WriteCalls;
        /// <summary>今読み込んでいるデザインの版 (テストがホストの代わりに持つ)。</summary>
        public static string DesignVersion = "v1";

        readonly AuditContext _audit;
        public AuditProbeController(AuditContext audit) => _audit = audit;

        [HttpGet("write"), Audit(AuditCategory.DataWrite)]
        public IActionResult Write()
        {
            WriteCalls++;
            _audit.AddTarget("Customer", "7", "Update");
            return Ok("done");
        }

        //処理の途中でデザインが差し替わる
        [HttpGet("swap"), Audit(AuditCategory.DataWrite)]
        public IActionResult Swap()
        {
            DesignVersion = "v2";
            return Ok();
        }

        //引数で監査レコードを受け取れない処理 (保存のインターセプタ・一括ファイル・メール) は Current から足す
        [HttpGet("ambient"), Audit(AuditCategory.Export)]
        public IActionResult Ambient()
        {
            AuditContext.Current!.AddTarget("Customer", "7", "Export");
            AuditContext.Current.AddCount("Rows", 1);
            return Ok();
        }

        [HttpGet("read"), Audit(AuditCategory.DataRead)]
        public IActionResult Read() => Ok();

        [HttpGet("plain")]
        public IActionResult Plain() => Ok();

        [HttpGet("throw"), Audit(AuditCategory.DataWrite)]
        public IActionResult Throw() => throw new InvalidOperationException("boom");

        //本体の権限チェック (AuthorizationChecker 等) が投げる型
        [HttpGet("denied"), Audit(AuditCategory.DataWrite)]
        public IActionResult DeniedByDesign() => throw LowCodeAccessDeniedException.Create("no permission");

        [HttpGet("fail"), Audit(AuditCategory.DataWrite)]
        public IActionResult Fail()
        {
            _audit.Fail("save error");
            return Ok();
        }

        [HttpGet("login"), Audit(AuditCategory.Authentication)]
        public IActionResult Login(string? user)
        {
            _audit.Event.Detail = $"LoginName={user}";
            if (user != "alice") return Unauthorized();
            _audit.Event.UserId = "user-alice";
            return Ok();
        }

        [HttpGet("token-policy"), Authorize(Policy = "Token"), Audit(AuditCategory.DataWrite)]
        public IActionResult TokenPolicy() => Ok(User.FindFirst(ClaimTypes.NameIdentifier)?.Value);

        [HttpGet("token-scheme"), Authorize(AuthenticationSchemes = "Token"), Audit(AuditCategory.DataWrite)]
        public IActionResult TokenScheme() => Ok(User.FindFirst(ClaimTypes.NameIdentifier)?.Value);

        [HttpGet("secret"), Authorize, Audit(AuditCategory.DataRead)]
        public IActionResult Secret() => Ok("secret");
    }

    /// <summary>
    /// ミドルウェアを TestServer で通す。二段の記録 (試行 → 結果)、認可ミドルウェアの 401、アクションの例外、
    /// コントローラからの上書き (対象・失敗・ユーザー)、Strict で書けないときの挙動、無効時の素通しを確認する。
    /// ミドルウェアは認証ミドルウェアより前に置く (本番と同じ並び)。
    /// </summary>
    public class AuditLogMiddlewareTest
    {
        /// <summary>X-User ヘッダがあればそのユーザー、無ければ 401。</summary>
        sealed class HeaderAuthHandler : AuthenticationHandler<AuthenticationSchemeOptions>
        {
            public HeaderAuthHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder) : base(options, logger, encoder) { }

            protected override Task<AuthenticateResult> HandleAuthenticateAsync()
            {
                var user = Request.Headers["X-User"].ToString();
                if (string.IsNullOrEmpty(user)) return Task.FromResult(AuthenticateResult.NoResult());
                var identity = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, user)], Scheme.Name);
                return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
            }
        }

        /// <summary>X-Token ヘッダのユーザー。照合した回数を数える。</summary>
        sealed class TokenAuthHandler : AuthenticationHandler<AuthenticationSchemeOptions>
        {
            public static int Calls;
            public TokenAuthHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder) : base(options, logger, encoder) { }

            protected override Task<AuthenticateResult> HandleAuthenticateAsync()
            {
                Calls++;
                var user = Request.Headers["X-Token"].ToString();
                if (string.IsNullOrEmpty(user)) return Task.FromResult(AuthenticateResult.NoResult());
                return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, user)], Scheme.Name)), Scheme.Name)));
            }
        }

        sealed class App : IAsyncDisposable
        {
            WebApplication? _app;
            public CapturingAuditSink Sink { get; } = new();
            public HttpClient Client => _app!.GetTestClient();

            /// <param name="exceptionHandlerInside">
            /// 例外ハンドラを監査ミドルウェアより内側 (後) に置く。テンプレートの UseExceptionHandlerSendToFront と同じ並びで、
            /// アクションの例外はミドルウェアまで上がらずエラー応答に変わる
            /// </param>
            public async Task StartAsync(AuditLogSettings settings, bool clearStartEvents = true, Func<HttpContext?, string>? designVersion = null, bool exceptionHandlerInside = false)
            {
                var builder = WebApplication.CreateBuilder();
                builder.WebHost.UseTestServer();
                builder.Logging.ClearProviders();
                builder.Services.AddAuthentication("Header").AddScheme<AuthenticationSchemeOptions, HeaderAuthHandler>("Header", null)
                    .AddScheme<AuthenticationSchemeOptions, TokenAuthHandler>("Token", null);
                builder.Services.AddAuthorization(o => o.AddPolicy("Token", p => p.AddAuthenticationSchemes("Token").RequireAuthenticatedUser()));
                builder.Services.AddControllers().AddApplicationPart(typeof(AuditProbeController).Assembly);
                builder.Services.AddAuditLog(settings, [Sink], designVersion);

                _app = builder.Build();
                void UseHandler() => _app.UseExceptionHandler(e => e.Run(async ctx => { ctx.Response.StatusCode = 500; await ctx.Response.WriteAsync("error"); }));
                if (!exceptionHandlerInside) UseHandler();
                _app.UseRouting();
                _app.UseAuditLog();
                _app.UseAuthentication();
                _app.UseAuthorization();
                if (exceptionHandlerInside) UseHandler();
                _app.MapControllers();
                await _app.StartAsync();
                if (clearStartEvents) Sink.Events.Clear(); //Application.Start / 掃除の記録は見ない
            }

            public async ValueTask DisposeAsync()
            {
                if (_app == null) return;
                await _app.StopAsync(); //本番の app.Run() の停止と同じ経路 (Dispose だけでは HostedService の StopAsync は走らない)
                await _app.DisposeAsync();
            }
        }

        static async Task<HttpResponseMessage> GetAsync(App app, string path, string? user = null, string? token = null)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, path);
            if (user != null) request.Headers.Add("X-User", user);
            if (token != null) request.Headers.Add("X-Token", token);
            request.Headers.UserAgent.ParseAdd("probe/1.0");
            return await app.Client.SendAsync(request);
        }

        [Test]
        public async Task WriteIsRecordedInTwoPhases_AttemptThenResult()
        {
            await using var app = new App();
            await app.StartAsync(new AuditLogSettings { Enabled = true });

            var response = await GetAsync(app, "/api/probe/write", user: "u1");

            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(app.Sink.Events, Has.Count.EqualTo(2));
            var attempt = app.Sink.Events[0];
            var result = app.Sink.Events[1];
            Assert.That(attempt.Result, Is.EqualTo(AuditResult.Attempt));
            Assert.That(attempt.Action, Is.EqualTo("AuditProbe.Write"));
            Assert.That(attempt.Category, Is.EqualTo(AuditCategory.DataWrite));
            Assert.That(attempt.UserId, Is.EqualTo("u1"), "前段でもユーザーが入る (ミドルウェアが認証を解決する)");
            Assert.That(attempt.Targets, Is.Empty);
            Assert.That(result.Result, Is.EqualTo(AuditResult.Success));
            Assert.That(result.Action, Is.EqualTo("AuditProbe.Write"));
            Assert.That(result.UserId, Is.EqualTo("u1"));
            Assert.That(result.UserAgent, Is.EqualTo("probe/1.0"));
            Assert.That(result.RequestId, Is.Not.Empty.And.EqualTo(attempt.RequestId), "2 行は RequestId で結ぶ");
            Assert.That(result.OccurredAtUtc, Is.GreaterThanOrEqualTo(attempt.OccurredAtUtc), "後段の時刻は操作が終わった時刻 (前段より前にならない)");
            Assert.That(result.Targets.Select(t => (t.Module, t.Id, t.Operation)).ToArray(), Is.EqualTo(new[] { ("Customer", "7", "Update") }));
        }

        [TestCase("token-policy")]
        [TestCase("token-scheme")]
        public async Task SchemeOfTheEndpointDecidesTheUserOfBothRows(string path)
        {
            await using var app = new App();
            await app.StartAsync(new AuditLogSettings { Enabled = true });
            TokenAuthHandler.Calls = 0;

            var response = await GetAsync(app, "/api/probe/" + path, user: "cookie-user", token: "token-user");
            Assert.That(await response.Content.ReadAsStringAsync(), Is.EqualTo("token-user"));
            Assert.That(app.Sink.Events.Select(e => (e.Result, e.UserId)), Is.EqualTo(new[] { (AuditResult.Attempt, "token-user"), (AuditResult.Success, "token-user") }));
            Assert.That(TokenAuthHandler.Calls, Is.EqualTo(1), "認可ミドルウェアと結果を共有する (照合は 1 回)");

            app.Sink.Events.Clear();
            Assert.That((await GetAsync(app, "/api/probe/" + path, user: "cookie-user")).StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(app.Sink.Events.Select(e => (e.Result, e.UserId)), Is.EqualTo(new[] { (AuditResult.Attempt, ""), (AuditResult.Denied, "") }), "トークンの無い要求を Cookie のユーザーにしない");

            app.Sink.Events.Clear();
            await GetAsync(app, "/api/probe/write", user: "cookie-user", token: "token-user");
            Assert.That(app.Sink.Events.Select(e => e.UserId), Is.EqualTo(new[] { "cookie-user", "cookie-user" }), "指定の無い口は既定のスキーム");
        }

        [Test]
        public async Task DesignVersionIsFixedPerRequest_AndTheSwitchIsRecorded()
        {
            //ホストの渡し方と同じ: リクエストの版は最初に聞かれた時に決めて持ち続け、リクエストの外は今読み込んでいる版
            AuditProbeController.DesignVersion = "v1";
            await using var app = new App();
            await app.StartAsync(new AuditLogSettings { Enabled = true },
                designVersion: http => http == null ? AuditProbeController.DesignVersion : (string)(http.Items["design"] ??= AuditProbeController.DesignVersion));

            await GetAsync(app, "/api/probe/swap", user: "u1");
            await GetAsync(app, "/api/probe/write", user: "u1");

            Assert.That(app.Sink.Events.Select(e => (e.Action, e.Result, e.DesignVersion)).ToArray(), Is.EqualTo(new[]
            {
                ("AuditProbe.Swap", AuditResult.Attempt, "v1"),
                ("Design.Loaded", AuditResult.Success, "v2"),
                ("AuditProbe.Swap", AuditResult.Success, "v1"), //差し替えの前に受け付けたリクエストは最後まで元の版
                ("AuditProbe.Write", AuditResult.Attempt, "v2"),
                ("AuditProbe.Write", AuditResult.Success, "v2"),
            }));
        }

        [Test]
        public async Task TheRecordOfTheRequestIsAvailableAsCurrent_AndCountsGoToDetail()
        {
            await using var app = new App();
            await app.StartAsync(new AuditLogSettings { Enabled = true });

            await GetAsync(app, "/api/probe/ambient", user: "u1");

            var result = app.Sink.Events.Single(e => e.Result == AuditResult.Success);
            Assert.That(result.Targets.Select(t => (t.Module, t.Id, t.Operation)).ToArray(), Is.EqualTo(new[] { ("Customer", "7", "Export") }));
            Assert.That(result.Detail, Is.EqualTo("Rows=1"));
            Assert.That(AuditContext.Current, Is.Null, "リクエストの外には漏れない");
        }

        [Test]
        public async Task ReadHasNoAttemptRow()
        {
            await using var app = new App();
            await app.StartAsync(new AuditLogSettings { Enabled = true });
            await GetAsync(app, "/api/probe/read", user: "u1");
            Assert.That(app.Sink.Events.Select(e => e.Result).ToArray(), Is.EqualTo(new[] { AuditResult.Success }));
        }

        [Test]
        public async Task UnattributedActionIsNotRecordedWhenItSucceeds()
        {
            //何を記録するかはコード ([Audit]) が決める。宣言の無いアクションは失敗と拒否だけ
            await using var app = new App();
            await app.StartAsync(new AuditLogSettings { Enabled = true });
            await GetAsync(app, "/api/probe/plain");
            Assert.That(app.Sink.Events, Is.Empty);
        }

        [Test]
        public async Task AuthorizationDenialIsRecordedAsDenied()
        {
            await using var app = new App();
            await app.StartAsync(new AuditLogSettings { Enabled = true });

            var denied = await GetAsync(app, "/api/probe/secret");
            var allowed = await GetAsync(app, "/api/probe/secret", user: "u1");

            Assert.That(denied.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(allowed.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            var e = app.Sink.Events[0];
            Assert.That(e.Action, Is.EqualTo("AuditProbe.Secret"));
            Assert.That(e.Result, Is.EqualTo(AuditResult.Denied));
            Assert.That(e.UserId, Is.Empty);
            Assert.That(app.Sink.Events.Select(x => x.Result).ToArray(), Is.EqualTo(new[] { AuditResult.Denied, AuditResult.Success }));
        }

        [Test]
        public async Task AccessDeniedExceptionIsRecordedAsDenied_NotFailure()
        {
            await using var app = new App();
            await app.StartAsync(new AuditLogSettings { Enabled = true });

            var response = await GetAsync(app, "/api/probe/denied", user: "u1");

            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.InternalServerError));
            Assert.That(app.Sink.Events.Select(e => e.Result).ToArray(), Is.EqualTo(new[] { AuditResult.Attempt, AuditResult.Denied }));
            Assert.That(app.Sink.Events[1].Detail, Is.EqualTo("no permission"));
        }

        [Test]
        public async Task ExceptionIsRecordedAsFailure_AfterAttempt()
        {
            await using var app = new App();
            await app.StartAsync(new AuditLogSettings { Enabled = true });

            var response = await GetAsync(app, "/api/probe/throw", user: "u1");

            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.InternalServerError));
            Assert.That(app.Sink.Events.Select(e => e.Result).ToArray(), Is.EqualTo(new[] { AuditResult.Attempt, AuditResult.Failure }));
            var e = app.Sink.Events[1];
            Assert.That(e.Detail, Is.EqualTo("boom"));
            Assert.That(e.UserId, Is.EqualTo("u1"));
        }

        [Test]
        public async Task ExceptionBehindAnInnerExceptionHandlerStillRecordsTheReason()
        {
            await using var app = new App();
            await app.StartAsync(new AuditLogSettings { Enabled = true }, exceptionHandlerInside: true);

            //例外は内側のハンドラが 500 の応答に変える。ミドルウェアはその応答を書く時点で例外をフィーチャーから取る
            var response = await GetAsync(app, "/api/probe/throw", user: "u1");

            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.InternalServerError));
            Assert.That(await response.Content.ReadAsStringAsync(), Is.EqualTo("error"));
            Assert.That(app.Sink.Events.Select(e => e.Result).ToArray(), Is.EqualTo(new[] { AuditResult.Attempt, AuditResult.Failure }));
            Assert.That(app.Sink.Events[1].Detail, Is.EqualTo("boom"));
        }

        [Test]
        public async Task ControllerCanMarkBusinessFailure()
        {
            await using var app = new App();
            await app.StartAsync(new AuditLogSettings { Enabled = true });
            var response = await GetAsync(app, "/api/probe/fail");
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            var e = app.Sink.Events.Last();
            Assert.That(e.Result, Is.EqualTo(AuditResult.Failure));
            Assert.That(e.Detail, Is.EqualTo("save error"));
        }

        [Test]
        public async Task LoginRecordsAttemptedNameAndSignedInUser()
        {
            await using var app = new App();
            await app.StartAsync(new AuditLogSettings { Enabled = true });

            await GetAsync(app, "/api/probe/login?user=mallory");
            await GetAsync(app, "/api/probe/login?user=alice");

            Assert.That(app.Sink.Events.Select(e => (e.Result, e.UserId, e.Detail)).ToArray(), Is.EqualTo(new[]
            {
                (AuditResult.Attempt, "", ""),
                (AuditResult.Denied, "", "LoginName=mallory"),
                (AuditResult.Attempt, "", ""),
                (AuditResult.Success, "user-alice", "LoginName=alice"),
            }));
        }

        [Test]
        public async Task StrictAttemptFailureBlocksTheOperation()
        {
            await using var app = new App();
            await app.StartAsync(new AuditLogSettings { Enabled = true, FailureMode = AuditFailureMode.Strict });
            app.Sink.Fail = true;
            var before = AuditProbeController.WriteCalls;

            //前段はアクションの前に書くので、書けなければアクションは実行されず、例外ハンドラが 500 を返す
            var response = await GetAsync(app, "/api/probe/write", user: "u1");

            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.InternalServerError));
            Assert.That(await response.Content.ReadAsStringAsync(), Is.EqualTo("error"));
            Assert.That(AuditProbeController.WriteCalls, Is.EqualTo(before), "操作は実行されない");
        }

        [Test]
        public async Task StrictResultFailureFailsTheResponse()
        {
            await using var app = new App();
            await app.StartAsync(new AuditLogSettings { Enabled = true, FailureMode = AuditFailureMode.Strict });
            app.Sink.Fail = true;

            //後段はレスポンスの先頭が出る前 (OnStarting) に走り、失敗はそこで例外になる。
            //Kestrel / IIS はこの時点ではレスポンス未開始なので例外ハンドラが 500 を返す。TestServer は開始済み扱いにするため例外がそのまま届く。
            //どちらでも「200 と本文は返らない」が契約
            //参照 (DataRead) には試行が無いので、最初に失敗する書き込みが後段になる
            var ex = Assert.ThrowsAsync<AuditLogException>(() => GetAsync(app, "/api/probe/read", user: "u1"));
            Assert.That(ex!.InnerException, Is.InstanceOf<IOException>());
        }

        [Test]
        public async Task BestEffortSinkFailureKeepsTheResponse()
        {
            await using var app = new App();
            await app.StartAsync(new AuditLogSettings { Enabled = true, FailureMode = AuditFailureMode.BestEffort });
            app.Sink.Fail = true;

            var response = await GetAsync(app, "/api/probe/write", user: "u1");

            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(await response.Content.ReadAsStringAsync(), Is.EqualTo("done"));
        }

        [Test]
        public async Task DisabledPassesThrough()
        {
            await using var app = new App();
            await app.StartAsync(new AuditLogSettings { Enabled = false });
            var response = await GetAsync(app, "/api/probe/write", user: "u1");
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(app.Sink.Events, Is.Empty);
        }

        [Test]
        public async Task StartAndStopAreRecordedAsSystemEvents()
        {
            var app = new App();
            await app.StartAsync(new AuditLogSettings { Enabled = true }, clearStartEvents: false);
            Assert.That(app.Sink.Events.Select(e => (e.Category, e.Action)).ToArray(), Is.EqualTo(new[] { (AuditCategory.System, "Application.Start") }));
            Assert.That(app.Sink.Events[0].Detail, Does.Contain("FailureMode=Strict").And.Contain("Sinks=CapturingAuditSink"));
            await app.DisposeAsync();
            Assert.That(app.Sink.Events.Last().Action, Is.EqualTo("Application.Stop"));
        }
    }
}
