using Codeer.LowCode.Blazor;
using Codeer.LowCode.Blazor.Extras.Server.Auth;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.Extensions.DependencyInjection;
using System.Security.Claims;

namespace Codeer.LowCode.Blazor.Extras.Server.AuditLog
{
    /// <summary>
    /// WebAPI (コントローラのアクション) を記録するミドルウェア。UseRouting の直後 (認可の前) に置く
    /// (<see cref="AuditLogExtensions.UseAuditLog"/>)。認可ミドルウェアの 401/403 やアンチフォージェリの 400 も見える位置。
    /// 認証は自分で解決する (アクションの認可の指定にスキームがあればそのスキーム、無ければ既定のスキームで AuthenticateAsync。結果は認証・認可のミドルウェアと共有される) ので、認証ミドルウェアより前に置いてもユーザーが入る。
    /// - 分類はアクションの <see cref="AuditAttribute"/>、名前は "Controller.Action"
    /// - コントローラを通らない口は、ライブラリが分類と名前を付けたもの (レコード API) だけを同じ形で記録する
    /// - 二段で書く: 操作の前に試行の行 (Result = Attempt。<see cref="AuditLogger.HasAttempt"/> の分類だけ)、
    ///   操作の後に結果の行。2 行は RequestId で結ぶ。前段が書けなければ (Strict) 操作を実行しない = 記録の無い操作は起きない
    /// - デザインの版 (<see cref="AuditEvent.DesignVersion"/>) は前段の前に決め、2 行とも同じ値を書く
    /// - 結果: 例外 = Failure (本体の権限拒否 LowCodeAccessDeniedException は Denied)、401/403 = Denied、その他 4xx/5xx = Failure。コントローラが <see cref="AuditContext"/> で上書きできる
    /// - 後段の書き込みはレスポンスの先頭が出る前 (OnStarting)。Strict で書けなければレスポンスは 500 になる
    ///   (操作自体はコミット済みのことがある = 前段の行だけが残り、結果は ILogger の Critical にある)
    /// </summary>
    public class AuditLogMiddleware
    {
        readonly RequestDelegate _next;
        readonly AuditLogger _logger;

        public AuditLogMiddleware(RequestDelegate next, AuditLogger logger)
        {
            _next = next;
            _logger = logger;
        }

        public async Task InvokeAsync(HttpContext context)
        {
            var endpoint = context.GetEndpoint();
            var name = endpoint?.Metadata.GetMetadata<ControllerActionDescriptor>() is { } action
                ? $"{action.ControllerName}.{action.ActionName}" : endpoint?.Metadata.GetMetadata<AuditActionName>()?.Name;
            if (name == null || !_logger.IsEnabled)
            {
                await _next(context);
                return;
            }

            var audit = context.RequestServices.GetRequiredService<AuditContext>();
            //引数で持ち回れない処理 (保存のインターセプタ・一括ファイル・メール) が対象を足せるよう、このリクエストの間だけ見えるようにする
            AuditContext.Current = audit;
            var e = audit.Event;
            e.Category = endpoint!.Metadata.GetMetadata<AuditAttribute>()?.Category ?? AuditCategory.Other;
            e.Action = name;
            //前段: 試行の記録。書けなければ (Strict) ここで例外 = 操作は実行されない
            var operation = await AuditOperation.BeginAsync(_logger, audit, context, () => ResolveUserIdAsync(context));

            //例外ハンドラ (UseExceptionHandler) がこのミドルウェアより内側にあると、例外はここまで上がらずエラー応答に変わる。
            //その応答を書く時点では例外がフィーチャーに残っているので、そこから理由を取る (ホストの並び順に依存しない)
            Task CompleteAsync(Exception? exception) => operation.CompleteAsync(exception ?? context.Features.Get<IExceptionHandlerFeature>()?.Error, result =>
            {
                var status = context.Response.StatusCode;
                if (status is StatusCodes.Status401Unauthorized or StatusCodes.Status403Forbidden) result.Result = AuditResult.Denied;
                else if (status >= StatusCodes.Status400BadRequest)
                {
                    result.Result = AuditResult.Failure;
                    if (string.IsNullOrEmpty(result.Detail)) result.Detail = $"HTTP {status}";
                }
            });

            context.Response.OnStarting(() => CompleteAsync(null));
            try
            {
                await _next(context);
            }
            catch (Exception ex)
            {
                //操作の失敗を記録する。ここで監査ログも書けなかった (Strict) 場合は Critical に残っているので、元の失敗をそのまま上げる
                try { await CompleteAsync(ex); } catch (AuditLogException) { }
                throw;
            }
        }

        //アクション以外の場所 (外部ログインのコールバック) から記録するときも、リクエストの情報を同じ形で入れる
        internal static void SetRequest(AuditEvent e, HttpContext context) => AuditOperation.SetRequest(e, context);

        //認証ミドルウェアより前に置かれるので、自分で解決する (認証が無いアプリでは空)。
        //認可の指定にスキームがある口 (アクセストークンの口など) は、認可ミドルウェアと同じくそのスキームだけを見る (一緒に付いてきた Cookie のユーザーにしない)
        static async Task<string> ResolveUserIdAsync(HttpContext context)
        {
            var endpoint = context.GetEndpoint();
            if (endpoint != null && context.RequestServices.GetService<IAuthorizationPolicyProvider>() is { } policies)
            {
                var policy = await AuthorizationPolicy.CombineAsync(policies, endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>(), endpoint.Metadata.GetOrderedMetadata<AuthorizationPolicy>());
                if (policy is { AuthenticationSchemes.Count: > 0 })
                {
                    var identities = new List<ClaimsIdentity>();
                    foreach (var scheme in policy.AuthenticationSchemes)
                    {
                        //複数あれば、認可ミドルウェアと同じく後のスキームが先に見られる
                        if (await context.AuthenticateAsync(scheme) is { Succeeded: true } result) identities.InsertRange(0, result.Principal.Identities);
                    }
                    return LoginPrincipal.GetUserId(new ClaimsPrincipal(identities));
                }
            }
            if (context.User.Identity?.IsAuthenticated != true)
            {
                var schemes = context.RequestServices.GetService<IAuthenticationSchemeProvider>();
                if (schemes != null && await schemes.GetDefaultAuthenticateSchemeAsync() != null)
                {
                    var result = await context.AuthenticateAsync();
                    if (result.Succeeded) context.User = result.Principal;
                }
            }
            return LoginPrincipal.GetUserId(context.User);
        }
    }
}
