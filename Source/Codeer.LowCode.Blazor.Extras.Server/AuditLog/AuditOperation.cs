using Codeer.LowCode.Blazor.Extras.Server.Auth;
using Microsoft.AspNetCore.Http;

namespace Codeer.LowCode.Blazor.Extras.Server.AuditLog
{
    /// <summary>
    /// 操作 1 つを二段で記録する手順 (WebAPI のミドルウェアと MCP の道具が使う)。
    /// <see cref="BeginAsync"/> = 操作の前に試行の行を書く (Strict で書けなければ例外 = 操作は実行されない)、<see cref="CompleteAsync"/> = 結果の行を書く。
    /// </summary>
    internal sealed class AuditOperation
    {
        readonly AuditLogger _logger;
        readonly AuditContext _audit;
        readonly HttpContext _http;
        readonly string _userId;
        bool _completed;

        AuditOperation(AuditLogger logger, AuditContext audit, HttpContext http, string userId) => (_logger, _audit, _http, _userId) = (logger, audit, http, userId);

        /// <param name="audit">この操作の監査レコード。分類と操作名は入れておく</param>
        public static async Task<AuditOperation> BeginAsync(AuditLogger logger, AuditContext audit, HttpContext http, Func<Task<string>> resolveUserId)
        {
            var e = audit.Event;
            SetRequest(e, http);
            //デザインの版はここで 1 つに決まり、この操作の間は変わらない (ホストがリクエストの版を固定する)
            e.DesignVersion = logger.GetDesignVersion(http);
            var userId = await resolveUserId();

            //分類を処理の中で決める Controller (AuditContext.StartAsync) が同じ形で書けるよう、書き方を渡しておく
            Task WriteAttemptAsync(AuditEvent current) => logger.WriteAsync(new AuditEvent
            {
                Category = current.Category, Action = current.Action, Result = AuditResult.Attempt,
                UserId = string.IsNullOrEmpty(current.UserId) ? userId : current.UserId,
                ClientIp = e.ClientIp, UserAgent = e.UserAgent, RequestId = e.RequestId, DesignVersion = e.DesignVersion,
            });
            audit.WriteAttemptAsync = WriteAttemptAsync;
            audit.AttemptWritten = AuditLogger.HasAttempt(e.Category);
            await WriteAttemptAsync(e);
            return new AuditOperation(logger, audit, http, userId);
        }

        /// <param name="exception">操作を失敗させた例外 (本体の権限拒否は Denied、ほかは Failure)</param>
        /// <param name="setResult">例外が無く、処理の側も結果を決めていないとき、結果を決める</param>
        public async Task CompleteAsync(Exception? exception, Action<AuditEvent>? setResult = null)
        {
            if (_completed) return;
            _completed = true;
            var e = _audit.Event;
            //後段の時刻は操作が終わった時刻 (レコードは操作の最初に作られるので取り直す。前段より前の時刻にしない)
            e.OccurredAtUtc = DateTime.UtcNow;
            if (string.IsNullOrEmpty(e.UserId)) e.UserId = LoginPrincipal.GetUserId(_http.User) is { Length: > 0 } id ? id : _userId;
            if (exception != null)
            {
                //本体の権限拒否 (LowCodeAccessDeniedException) は 401/403 と同じ Denied。それ以外の例外は Failure
                e.Result = exception is LowCodeAccessDeniedException ? AuditResult.Denied : AuditResult.Failure;
                if (string.IsNullOrEmpty(e.Detail)) e.Detail = exception.Message;
            }
            else if (e.Result == AuditResult.Success)
            {
                setResult?.Invoke(e);
            }
            //件数・補足 (AddCount / AddNote) を Detail の先頭に入れる
            e.Detail = _audit.ComposeDetail();
            await _logger.WriteAsync(e);
        }

        //リクエストの情報 (接続元・RequestId)
        internal static void SetRequest(AuditEvent e, HttpContext context)
        {
            e.ClientIp = context.Connection.RemoteIpAddress?.ToString() ?? string.Empty;
            e.UserAgent = context.Request.Headers.UserAgent.ToString();
            e.RequestId = context.TraceIdentifier;
        }
    }
}
