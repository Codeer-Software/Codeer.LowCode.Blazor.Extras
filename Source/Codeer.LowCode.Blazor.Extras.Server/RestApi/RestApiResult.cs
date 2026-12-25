using Codeer.LowCode.Blazor.Extras.Server.AuditLog;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Net.Http.Headers;
using System.Text.Json;

namespace Codeer.LowCode.Blazor.Extras.Server.RestApi
{
    /// <summary>JSON の応答。書き方はホストの JSON の設定によらない。</summary>
    internal sealed class RestApiResult(int status, object? body, string? version = null, string? location = null) : IActionResult
    {
        public int Status { get; } = status;
        public object? Body { get; } = body;

        public async Task ExecuteResultAsync(ActionContext context)
        {
            var response = context.HttpContext.Response;
            response.StatusCode = Status;
            response.Headers.CacheControl = "no-store";
            if (version != null) response.Headers.ETag = $"\"{version}\"";
            if (location != null) response.Headers.Location = location;
            if (Body == null) return;
            response.ContentType = Status >= StatusCodes.Status400BadRequest ? "application/problem+json" : "application/json";
            await response.WriteAsync(JsonSerializer.Serialize(Body, RecordValues.JsonOptions), context.HttpContext.RequestAborted);
        }

        /// <summary>RFC 9457 の problem。監査ログの結果 (失敗か拒否) と理由もここで入れる。</summary>
        public static RestApiResult Problem(HttpContext http, RecordException e)
        {
            var reason = $"{e.Code}: {e.Message}";
            if (e.Status == StatusCodes.Status403Forbidden) AuditContext.Current?.Deny(reason);
            else AuditContext.Current?.Fail(reason);

            var body = new Dictionary<string, object?>
            {
                ["type"] = "about:blank",
                ["title"] = ReasonPhrases.GetReasonPhrase(e.Status),
                ["status"] = e.Status,
                ["detail"] = e.Message,
                ["code"] = e.Unreverted.Count > 0 ? RecordErrorCodes.Unreverted : e.Code,
                ["requestId"] = http.TraceIdentifier,
            };
            if (e.Operation != null) body["operation"] = e.Operation;
            if (e.Errors.Count > 0) body["errors"] = e.Errors;
            if (e.Unreverted.Count > 0) body["unreverted"] = e.Unreverted.Select(x => new { module = x.ModuleName, id = x.Id, kind = x.Kind.ToString() });
            return new RestApiResult(e.Status, body);
        }

        /// <summary>添付の中身。中身を確かめていないファイルをブラウザに開かせない。</summary>
        public static IActionResult File(HttpContext http, Stream content, string? fileName, Guid guid)
        {
            http.Response.Headers.CacheControl = "no-store";
            http.Response.Headers.XContentTypeOptions = "nosniff";
            return new FileStreamResult(content, "application/octet-stream")
            {
                FileDownloadName = fileName ?? string.Empty,
                EntityTag = guid == Guid.Empty ? null : new EntityTagHeaderValue($"\"{guid:N}\""),
                EnableRangeProcessing = true,
            };
        }
    }
}
