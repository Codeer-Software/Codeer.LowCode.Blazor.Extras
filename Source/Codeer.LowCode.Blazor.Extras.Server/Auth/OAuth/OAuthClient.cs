using Microsoft.AspNetCore.DataProtection;
using System.Text.Json;

namespace Codeer.LowCode.Blazor.Extras.Server.Auth.OAuth
{
    /// <summary>
    /// 登録されたクライアント。サーバーは登録を保存しない: クライアント ID が、登録内容 (名前と戻り先) をこのアプリの鍵で保護したものになっている。
    /// 改ざんした ID・ほかのアプリが発行した ID は読めない。秘密は持たない (PKCE が必須の公開クライアント)。
    /// </summary>
    internal sealed record OAuthClient(string Name, string[] RedirectUris)
    {
        const string Purpose = "Codeer.LowCode.Blazor.Extras.Server.Auth.OAuth.Client";

        //クライアント ID の長さの上限 (登録できる内容の上限から十分に大きい値。URL に載るので際限なくは受けない)
        const int MaxClientIdLength = 4096;

        public string ToClientId(IDataProtectionProvider provider)
            => provider.CreateProtector(Purpose).Protect(JsonSerializer.Serialize(this));

        public static OAuthClient? FromClientId(IDataProtectionProvider provider, string? clientId)
        {
            if (string.IsNullOrEmpty(clientId) || clientId.Length > MaxClientIdLength) return null;
            try
            {
                return JsonSerializer.Deserialize<OAuthClient>(provider.CreateProtector(Purpose).Unprotect(clientId));
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>認可要求の戻り先が登録したものか。PC の中に戻る URL はポートを見ない (クライアントが空いているポートを毎回選ぶ)。</summary>
        public bool HasRedirectUri(string? redirectUri)
        {
            if (string.IsNullOrEmpty(redirectUri)) return false;
            foreach (var registered in RedirectUris)
            {
                if (string.Equals(registered, redirectUri, StringComparison.Ordinal)) return true;
                if (IsLoopback(registered, out var a) && IsLoopback(redirectUri, out var b)
                    && string.Equals(a.Host, b.Host, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(a.AbsolutePath, b.AbsolutePath, StringComparison.Ordinal)
                    && string.Equals(a.Query, b.Query, StringComparison.Ordinal)) return true;
            }
            return false;
        }

        /// <summary>利用者の PC の中に戻る URL か (http で、ホストが localhost / 127.0.0.1 / [::1])。</summary>
        public static bool IsLoopback(string uri, out Uri parsed)
        {
            if (!Uri.TryCreate(uri, UriKind.Absolute, out parsed!)) return false;
            if (parsed.Scheme != Uri.UriSchemeHttp || !string.IsNullOrEmpty(parsed.UserInfo) || !string.IsNullOrEmpty(parsed.Fragment)) return false;
            return parsed.Host is "localhost" or "127.0.0.1" or "[::1]";
        }
    }
}
