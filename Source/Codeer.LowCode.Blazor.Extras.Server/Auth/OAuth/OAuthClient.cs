using Microsoft.AspNetCore.DataProtection;
using System.Text.Json;

namespace Codeer.LowCode.Blazor.Extras.Server.Auth.OAuth
{
    /// <summary>
    /// クライアント。前もって登録したもの (設定の <see cref="OAuthServerSettings.Clients"/> か画面。<see cref="Registered"/> がある) か、
    /// 自分で登録したもの (秘密を持たない公開クライアント。PKCE が必須)。
    /// </summary>
    internal sealed record OAuthClient(string ClientId, string Name, string[] RedirectUris, OAuthRegisteredClient? Registered = null)
    {
        /// <summary>同意画面に出す名前。</summary>
        public string ConsentName => !string.IsNullOrWhiteSpace(Name) ? Name : Registered != null ? ClientId : RedirectHost;

        /// <summary>
        /// 監査に残す表示。自分で登録したクライアントの名前は誰でも名乗れるので、設定で認めた戻り先のホストを添える (前もって登録したクライアントの ID と紛れない)。
        /// ホストは認可で実際に使った戻り先のもの (戻り先をいくつも登録したクライアントがある)。
        /// </summary>
        public string GetDisplay(string? redirectUri)
        {
            if (Registered != null) return ClientId;
            var host = HostOf(redirectUri);
            return string.IsNullOrWhiteSpace(Name) ? host : $"{Name} ({host})";
        }

        string RedirectHost => HostOf(RedirectUris.FirstOrDefault());

        static string HostOf(string? uri) => Uri.TryCreate(uri, UriKind.Absolute, out var parsed) ? parsed.Host : string.Empty;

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

    /// <summary>
    /// 自分で登録したクライアントのクライアント ID。サーバーは登録を保存しない: クライアント ID が、登録内容 (名前と戻り先) をこのアプリの鍵で保護したものになっている。
    /// 改ざんした ID・ほかのアプリが発行した ID は読めない。
    /// </summary>
    internal static class OAuthDynamicClientId
    {
        const string Purpose = "Codeer.LowCode.Blazor.Extras.Server.Auth.OAuth.Client";

        //クライアント ID の長さの上限 (登録できる内容の上限から十分に大きい値。URL に載るので際限なくは受けない)
        const int MaxLength = 4096;

        sealed record Registration(string Name, string[] RedirectUris);

        public static string Create(IDataProtectionProvider provider, string name, string[] redirectUris)
            => provider.CreateProtector(Purpose).Protect(JsonSerializer.Serialize(new Registration(name, redirectUris)));

        public static OAuthClient? Read(IDataProtectionProvider provider, string? clientId)
        {
            if (string.IsNullOrEmpty(clientId) || clientId.Length > MaxLength) return null;
            try
            {
                var registration = JsonSerializer.Deserialize<Registration>(provider.CreateProtector(Purpose).Unprotect(clientId));
                return registration == null ? null : new OAuthClient(clientId, registration.Name, registration.RedirectUris);
            }
            catch (Exception)
            {
                return null;
            }
        }
    }
}
