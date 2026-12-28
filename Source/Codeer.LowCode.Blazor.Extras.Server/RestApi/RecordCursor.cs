using Codeer.LowCode.Blazor.Extras.Server.Auth;
using Codeer.LowCode.Blazor.Extras.Server.Properties;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Codeer.LowCode.Blazor.Extras.Server.RestApi
{
    /// <summary>
    /// 一覧の続きの位置。並びの指定が無ければ最後に返した Id (LastId)、あればページ番号 (Page) と 1 ページの件数 (Limit)。
    /// Data Protection で保護した文字列にして渡し、返ってきたら、同じ人の同じ条件の要求かを確かめる。
    /// </summary>
    internal sealed record RecordCursor(string Query, int Total, string[]? LastId, int Page, int Limit)
    {
        static IDataProtector Protector(HttpContext http) => http.RequestServices.GetRequiredService<IDataProtectionProvider>()
            .CreateProtector("Codeer.LowCode.Blazor.Extras.RestApi.Cursor", LoginPrincipal.GetUserId(http.User));

        /// <summary>条件・並び・項目の指定の印 (続きの要求が同じ指定かを比べる)。</summary>
        public static string HashQuery(params string[] parts) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(parts))))[..32];

        public string Write(HttpContext http) => Protector(http).Protect(JsonSerializer.Serialize(this));

        public static RecordCursor Read(HttpContext http, string text, string query)
        {
            RecordCursor? cursor = null;
            try
            {
                cursor = JsonSerializer.Deserialize<RecordCursor>(Protector(http).Unprotect(text));
            }
            catch (Exception e) when (e is CryptographicException or FormatException or JsonException) { }
            if (cursor == null || cursor.Query != query) throw new RecordException(StatusCodes.Status400BadRequest, RecordErrorCodes.InvalidCursor, Resources.RestApi_InvalidCursor);
            return cursor;
        }
    }
}
