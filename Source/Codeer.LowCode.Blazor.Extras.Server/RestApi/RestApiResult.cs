using Codeer.LowCode.Blazor.Extras.Server.AuditLog;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

namespace Codeer.LowCode.Blazor.Extras.Server.RestApi
{
    /// <summary>JSON の応答。書き方はホストの JSON の設定によらない。</summary>
    /// <param name="isMetadata">レコードではなくアプリの説明。中身が同じなら 304 を返す (人・言語で変わるので、ETag は中身から作り、共有のキャッシュには残させない)</param>
    internal sealed class RestApiResult(int status, object? body, string? version = null, string? location = null, bool isMetadata = false) : IActionResult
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
            if (isMetadata)
            {
                var json = JsonSerializer.SerializeToUtf8Bytes(Body, RecordValues.JsonOptions);
                var tag = new EntityTagHeaderValue($"\"{WebEncoders.Base64UrlEncode(SHA256.HashData(json))}\"");
                response.Headers.CacheControl = "private, no-cache";
                response.Headers.Vary = "Authorization, Accept-Language";
                response.GetTypedHeaders().ETag = tag;
                if (context.HttpContext.Request.GetTypedHeaders().IfNoneMatch.Any(e => e.Equals(EntityTagHeaderValue.Any) || e.Compare(tag, useStrongComparison: false)))
                {
                    response.StatusCode = StatusCodes.Status304NotModified;
                    return;
                }
                response.ContentType = "application/json";
                response.ContentLength = json.Length;
                await response.Body.WriteAsync(json, context.HttpContext.RequestAborted);
                return;
            }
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
