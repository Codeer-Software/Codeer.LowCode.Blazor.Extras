using Codeer.LowCode.Blazor.Extras.Server.Properties;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using OpenIddict.Abstractions;
using System.Net;
using System.Text;
using System.Text.Json;

namespace Codeer.LowCode.Blazor.Extras.Server.Auth.OAuth
{
    /// <summary>同意画面と、押されたのがその画面のボタンであることの確認。</summary>
    internal static class OAuthConsentPage
    {
        const string Purpose = "Codeer.LowCode.Blazor.Extras.Server.Auth.OAuth.Consent";
        static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

        static ITimeLimitedDataProtector Protector(IDataProtectionProvider provider) => provider.CreateProtector(Purpose).ToTimeLimitedDataProtector();

        //同意は、この人・このクライアント・この戻り先・この要求 (宛先とスコープ) に対するもの
        static string Binding(string userId, OpenIddictRequest request, IReadOnlyList<string> resourceUrls, IReadOnlyList<string> scopes)
            => JsonSerializer.Serialize(new object?[] { userId, request.ClientId, request.RedirectUri, request.State, request.CodeChallenge, resourceUrls, scopes });

        public static string CreateToken(IDataProtectionProvider provider, string userId, OpenIddictRequest request, IReadOnlyList<string> resourceUrls, IReadOnlyList<string> scopes)
            => Protector(provider).Protect(Binding(userId, request, resourceUrls, scopes), Lifetime);

        public static bool IsValidToken(IDataProtectionProvider provider, string? token, string userId, OpenIddictRequest request, IReadOnlyList<string> resourceUrls, IReadOnlyList<string> scopes)
        {
            if (string.IsNullOrEmpty(token)) return false;
            try
            {
                return Protector(provider).Unprotect(token) == Binding(userId, request, resourceUrls, scopes);
            }
            catch (Exception)
            {
                return false;
            }
        }

        static string ScopeText(string scope) => scope switch
        {
            OAuthScopes.DataRead => Resources.OAuth_ScopeDataRead,
            OAuthScopes.DataWrite => Resources.OAuth_ScopeDataWrite,
            _ => scope,
        };

        public static async Task WriteAsync(HttpContext http, OpenIddictRequest request, OAuthClient client, string userName, IReadOnlyList<string> scopes, string consentToken)
        {
            static string E(string? text) => WebUtility.HtmlEncode(text ?? string.Empty);

            var hidden = new StringBuilder();
            foreach (var p in request.GetParameters().Where(p => p.Key is not ("consent_decision" or "consent_token")))
                hidden.Append($"<input type=\"hidden\" name=\"{E(p.Key)}\" value=\"{E((string?)p.Value)}\">");
            hidden.Append($"<input type=\"hidden\" name=\"consent_token\" value=\"{E(consentToken)}\">");

            var scopeItems = string.Concat(scopes.Select(scope => $"<li>{E(ScopeText(scope))}</li>"));
            //自分で登録したクライアントの名前は登録した側が決めた文字 (誰でも名乗れる)。届け先は設定で認めた戻り先だけなので、戻り先を必ず見せる
            var html = $$"""
                <!DOCTYPE html>
                <html>
                <head>
                <meta charset="utf-8">
                <meta name="viewport" content="width=device-width, initial-scale=1">
                <title>{{E(Resources.OAuth_ConsentTitle)}}</title>
                <style>
                body { font-family: system-ui, sans-serif; background: #f3f4f6; margin: 0; padding: 2rem 1rem; color: #111827; }
                main { max-width: 30rem; margin: 0 auto; background: #fff; border-radius: .5rem; padding: 1.5rem; box-shadow: 0 1px 3px rgba(0,0,0,.15); }
                h1 { font-size: 1.25rem; margin: 0 0 1rem; }
                p { line-height: 1.6; margin: 0 0 .75rem; overflow-wrap: anywhere; }
                ul { line-height: 1.6; margin: 0 0 .75rem; padding-left: 1.5rem; }
                .sub { color: #4b5563; font-size: .875rem; }
                .buttons { display: flex; gap: .75rem; margin-top: 1.5rem; }
                button { flex: 1; padding: .625rem 1rem; border-radius: .375rem; border: 1px solid #d1d5db; background: #fff; font-size: 1rem; cursor: pointer; }
                button.allow { background: #2563eb; border-color: #2563eb; color: #fff; }
                </style>
                </head>
                <body>
                <main>
                <h1>{{E(Resources.OAuth_ConsentTitle)}}</h1>
                <p>{{E(string.Format(Resources.OAuth_ConsentMessage, client.ConsentName, userName))}}</p>
                <p>{{E(Resources.OAuth_ConsentScope)}}</p>
                <ul>{{scopeItems}}</ul>
                <p class="sub">{{E(string.Format(Resources.OAuth_ConsentRedirect, request.RedirectUri))}}</p>
                <form method="post" action="{{E($"{http.Request.PathBase}/{OAuthServer.AuthorizationPath}")}}">
                {{hidden}}
                <div class="buttons">
                <button type="submit" name="consent_decision" value="deny">{{E(Resources.OAuth_ConsentDeny)}}</button>
                <button type="submit" name="consent_decision" value="allow" class="allow">{{E(Resources.OAuth_ConsentAllow)}}</button>
                </div>
                </form>
                </main>
                </body>
                </html>
                """;

            http.Response.StatusCode = StatusCodes.Status200OK;
            http.Response.ContentType = "text/html; charset=utf-8";
            http.Response.Headers.CacheControl = "no-store";
            //ほかのサイトの枠の中に出させない (押させる攻撃の対策)
            http.Response.Headers.XFrameOptions = "DENY";
            http.Response.Headers.ContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'; frame-ancestors 'none'";
            await http.Response.WriteAsync(html);
        }
    }
}
