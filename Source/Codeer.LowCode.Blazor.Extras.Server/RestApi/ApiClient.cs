using OpenIddict.Abstractions;
using System.Security.Claims;

namespace Codeer.LowCode.Blazor.Extras.Server.RestApi
{
    /// <summary>アクセストークンでつないだ外部のクライアントの情報 (認証した主体から読む)。</summary>
    internal static class ApiClient
    {
        /// <summary>クライアントの表示 (監査ログに入れる)。トークンでの接続でなければ null。</summary>
        public static string? GetName(ClaimsPrincipal? user) => user?.FindFirst("oauth_client_display")?.Value;

        public const string DataWrite = "data.write";

        /// <summary>アクセストークンにスコープがあるか。</summary>
        public static bool HasScope(ClaimsPrincipal user, string scope)
            => user.HasScope(scope) || user.FindAll("scope").Any(e => e.Value.Split(' ').Contains(scope));
    }
}
