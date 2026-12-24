using Codeer.LowCode.Blazor.Extras.Server.Properties;
using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using OpenIddict.Abstractions;
using OpenIddict.Server;
using OpenIddict.Server.AspNetCore;
using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace Codeer.LowCode.Blazor.Extras.Server.Auth.OAuth
{
    /// <summary>
    /// アプリに組み込む OAuth 2.1 の認可サーバー (認可コード + PKCE)。Cookie を持てない外部のクライアント (MCP のクライアントなど) が、
    /// ログインした人の権限でアプリの口を呼ぶためのアクセストークンを発行する。プロトコルの処理は OpenIddict。
    /// <code>
    /// builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    ///     .AddCookie(...)
    ///     .AddOAuthServer(settings, http => LoginAccountStore.Create(designData, db));
    /// ...
    /// app.MapOAuthServer();
    /// app.MapXxx("/mcp").RequireAuthorization(OAuthServer.AuthorizationPolicy);   // アクセストークンで守る口
    /// </code>
    /// <para>
    /// 口: 認可 <c>connect/authorize</c> / トークン <c>connect/token</c> / クライアントの登録 <c>connect/register</c> /
    /// メタデータ <c>.well-known/oauth-authorization-server</c> と <c>.well-known/oauth-protected-resource</c>。
    /// </para>
    /// <para>
    /// ログインは今のログイン画面と Cookie をそのまま使う (未ログインの認可要求はログイン画面へ送り、戻ってから同意画面を出す)。
    /// トークンにはユーザー Id とセッションの印を入れ、口を呼ぶたび・トークンを更新するたびに今のユーザー行と照合する
    /// (パスワード変更・停止・管理者による失効で、発行済みのトークンも使えなくなる。印の列が無い設計では照合しないので、Cookie と同じく失効させる手段が無い = 更新し続ける限り使える)。
    /// </para>
    /// <para>
    /// サーバーは何も保存しない (DB の表は要らない): クライアント ID は登録内容を保護したもの、トークンは内容を保護したもの。鍵は ASP.NET Core の Data Protection
    /// (認証 Cookie と同じ鍵。鍵が失われるとトークンは全部無効になり、クライアントはつなぎ直す)。使用済みの認可コードは <c>IDistributedCache</c> に覚える。
    /// </para>
    /// </summary>
    public static class OAuthServer
    {
        /// <summary>アクセストークン (Authorization: Bearer) の認証スキーム。</summary>
        public const string AuthenticationScheme = "OAuthBearer";

        /// <summary>アクセストークンで認証された要求だけを通す認可ポリシー。守る口に RequireAuthorization で付ける。</summary>
        public const string AuthorizationPolicy = "OAuthBearer";

        internal const string AuthorizationPath = "connect/authorize";
        internal const string TokenPath = "connect/token";
        internal const string RegistrationPath = "connect/register";
        internal const string ServerMetadataPath = ".well-known/oauth-authorization-server";
        internal const string ResourceMetadataPath = ".well-known/oauth-protected-resource";

        //認可コード 1 つごとの番号 (使用済みの判定に使う)
        const string CodeIdClaim = "oauth_code_id";
        const string ConsentPurpose = "Codeer.LowCode.Blazor.Extras.Server.Auth.OAuth.Consent";
        static readonly TimeSpan ConsentLifetime = TimeSpan.FromMinutes(10);
        static readonly TimeSpan CodeLifetime = TimeSpan.FromMinutes(5);
        const int MaxRegistrationBytes = 16 * 1024;

        /// <summary>
        /// 認可サーバーとアクセストークンの認証スキーム・認可ポリシーを登録する。
        /// accounts はセッションの印の照合に使うユーザーの表 (Cookie の OnValidatePrincipal に渡しているものと同じ。契約が無ければ null)。
        /// signInScheme はログイン済みかを見る Cookie のスキーム。使用済みの認可コードの置き場に IDistributedCache が要る。
        /// </summary>
        public static AuthenticationBuilder AddOAuthServer(this AuthenticationBuilder builder, OAuthServerSettings settings, Func<HttpContext, LoginAccountStore?> accounts,
            string signInScheme = CookieAuthenticationDefaults.AuthenticationScheme)
        {
            var services = builder.Services;
            var state = new OAuthServerState(settings, accounts, signInScheme);
            services.AddSingleton(state);
            services.AddDataProtection();

            services.AddOpenIddict()
                .AddServer(options =>
                {
                    options.SetAuthorizationEndpointUris(AuthorizationPath)
                        .SetTokenEndpointUris(TokenPath)
                        .SetConfigurationEndpointUris(ServerMetadataPath, ".well-known/openid-configuration");
                    options.AllowAuthorizationCodeFlow().AllowRefreshTokenFlow();
                    options.RequireProofKeyForCodeExchange();
                    //検証の値は S256 だけ (そのまま送る plain は受けない)
                    options.Configure(o => o.CodeChallengeMethods.Remove(CodeChallengeMethods.Plain));
                    options.RegisterScopes([.. settings.Scopes, Scopes.OfflineAccess]);
                    //トークンを使う先 (resource) は守る口 1 つで、URL はリクエストのホストで決まる。下の検証で見る
                    options.DisableResourceValidation();
                    options.SetAuthorizationCodeLifetime(CodeLifetime);
                    options.SetAccessTokenLifetime(TimeSpan.FromMinutes(settings.AccessTokenMinutes));
                    options.SetRefreshTokenLifetime(TimeSpan.FromDays(settings.RefreshTokenDays));

                    //クライアントとトークンを保存しない (クライアントの検証は下のハンドラ、トークンは内容を保護したもの)
                    options.EnableDegradedMode();
                    options.UseDataProtection();
                    //ID トークン用の鍵 (発行しないが登録は要る)。アクセストークン・リフレッシュトークン・認可コードは Data Protection の鍵
                    options.AddEphemeralEncryptionKey().AddEphemeralSigningKey();
                    options.UseAspNetCore();

                    options.AddEventHandler<OpenIddictServerEvents.ValidateAuthorizationRequestContext>(b => b.UseInlineHandler(context =>
                    {
                        var client = OAuthClient.FromClientId(Protection(context.Transaction), context.ClientId);
                        if (client == null) context.Reject(Errors.InvalidClient, "The client is not registered.");
                        else if (!client.HasRedirectUri(context.RedirectUri)) context.Reject(Errors.InvalidRequest, "The redirect_uri is not registered for the client.");
                        //登録の後で設定から外した戻り先には送らない (クライアント ID は保存していないので、外した時点で止める所はここ)
                        else if (!state.IsAllowedRedirectUri(context.RedirectUri!)) context.Reject(Errors.InvalidRequest, "The redirect_uri is not allowed by this server.");
                        else if (!state.IsValidResource(Http(context.Transaction).Request, (string?)context.Request["resource"])) context.Reject(Errors.InvalidTarget, "The resource is not served by this server.");
                        return default;
                    }));
                    options.AddEventHandler<OpenIddictServerEvents.ValidateTokenRequestContext>(b => b.UseInlineHandler(context =>
                    {
                        var client = OAuthClient.FromClientId(Protection(context.Transaction), context.ClientId);
                        if (client == null) context.Reject(Errors.InvalidClient, "The client is not registered.");
                        //戻り先を設定から全部外されたクライアントは、トークンの更新もできない
                        else if (!client.RedirectUris.Any(state.IsAllowedRedirectUri)) context.Reject(Errors.InvalidClient, "The client is not allowed by this server.");
                        else if (!state.IsValidResource(Http(context.Transaction).Request, (string?)context.Request["resource"])) context.Reject(Errors.InvalidTarget, "The resource is not served by this server.");
                        return default;
                    }));
                    options.AddEventHandler<OpenIddictServerEvents.HandleAuthorizationRequestContext>(b => b.UseInlineHandler(context => HandleAuthorizationAsync(context, state)));
                    options.AddEventHandler<OpenIddictServerEvents.HandleTokenRequestContext>(b => b.UseInlineHandler(context => HandleTokenAsync(context, state)));
                    options.AddEventHandler<OpenIddictServerEvents.HandleConfigurationRequestContext>(b => b.UseInlineHandler(context =>
                    {
                        context.Metadata["registration_endpoint"] = AppUrl(Http(context.Transaction).Request, RegistrationPath);
                        return default;
                    }));
                })
                .AddValidation(options =>
                {
                    options.UseLocalServer();
                    options.UseDataProtection();
                    options.UseAspNetCore();
                });

            builder.AddScheme<AuthenticationSchemeOptions, OAuthBearerHandler>(AuthenticationScheme, null);
            services.AddAuthorizationBuilder().AddPolicy(AuthorizationPolicy, policy => policy.AddAuthenticationSchemes(AuthenticationScheme).RequireAuthenticatedUser());
            return builder;
        }

        /// <summary>クライアントの登録の口と、守る口のメタデータ (どの認可サーバーのトークンを受けるか) を出す。</summary>
        public static void MapOAuthServer(this IEndpointRouteBuilder endpoints)
        {
            var state = endpoints.ServiceProvider.GetRequiredService<OAuthServerState>();
            endpoints.MapPost(RegistrationPath, context => RegisterAsync(context, state));
            RequestDelegate metadata = context => context.Response.WriteAsJsonAsync(new Dictionary<string, object>
            {
                ["resource"] = state.ResourceUrl(context.Request),
                ["authorization_servers"] = new[] { AppUrl(context.Request, string.Empty) },
                ["scopes_supported"] = state.Settings.Scopes,
                ["bearer_methods_supported"] = new[] { "header" },
            });
            endpoints.MapGet(ResourceMetadataPath, metadata);
            endpoints.MapGet(ResourceMetadataPath + "/" + state.Settings.ResourcePath.TrimStart('/'), metadata);
        }

        //アプリのルートからの URL (リクエストのスキーム・ホスト・PathBase から)
        internal static string AppUrl(HttpRequest request, string path)
            => $"{request.Scheme}://{request.Host}{request.PathBase}/{path.TrimStart('/')}";

        static HttpContext Http(OpenIddictServerTransaction transaction)
            => transaction.GetHttpRequest()?.HttpContext ?? throw new InvalidOperationException("The OAuth server needs an HTTP request.");

        static IDataProtectionProvider Protection(OpenIddictServerTransaction transaction)
            => Http(transaction).RequestServices.GetRequiredService<IDataProtectionProvider>();

        static async ValueTask HandleAuthorizationAsync(OpenIddictServerEvents.HandleAuthorizationRequestContext context, OAuthServerState state)
        {
            var http = Http(context.Transaction);
            var request = context.Request;

            //未ログインならログイン画面へ (ログインの後、同じ認可要求に戻る)
            var login = await http.AuthenticateAsync(state.SignInScheme);
            var userId = LoginPrincipal.GetUserId(login.Principal);
            if (!login.Succeeded || string.IsNullOrEmpty(userId))
            {
                var returnUrl = $"{http.Request.PathBase}/{AuthorizationPath}?{ToQuery(request)}";
                http.Response.Redirect($"{http.Request.PathBase}/{state.Settings.LoginPath.TrimStart('/')}?returnUrl={Uri.EscapeDataString(returnUrl)}");
                context.HandleRequest();
                return;
            }

            var client = OAuthClient.FromClientId(http.RequestServices.GetRequiredService<IDataProtectionProvider>(), request.ClientId)!;
            var scopes = state.GrantedScopes(request.GetScopes());
            var consent = http.RequestServices.GetRequiredService<IDataProtectionProvider>().CreateProtector(ConsentPurpose).ToTimeLimitedDataProtector();
            //同意は、この人・このクライアント・この戻り先・この要求に対するもの
            var consentBinding = string.Join("\n", userId, request.ClientId, request.RedirectUri, request.State, request.CodeChallenge, string.Join(" ", scopes));

            var decision = (string?)request["consent_decision"];
            if (!HttpMethods.IsPost(http.Request.Method) || string.IsNullOrEmpty(decision) || !IsConsentFor(consent, (string?)request["consent_token"], consentBinding))
            {
                await WriteConsentPageAsync(http, request, client, LoginPrincipal.GetDisplayName(login.Principal), scopes, consent.Protect(consentBinding, ConsentLifetime));
                context.HandleRequest();
                return;
            }
            if (decision != "allow")
            {
                context.Reject(Errors.AccessDenied, "The user denied the request.");
                return;
            }

            var identity = new ClaimsIdentity(TokenValidationParameters.DefaultAuthenticationType, ClaimTypes.Name, ClaimTypes.Role);
            identity.AddClaim(new Claim(Claims.Subject, userId));
            //守る口では Cookie と同じ形でユーザーを読めるようにする (LoginPrincipal.GetUserId)
            identity.AddClaim(new Claim(ClaimTypes.NameIdentifier, userId));
            identity.AddClaim(new Claim(ClaimTypes.Name, LoginPrincipal.GetDisplayName(login.Principal)));
            var stamp = LoginPrincipal.GetSessionStamp(login.Principal);
            if (!string.IsNullOrEmpty(stamp)) identity.AddClaim(new Claim(LoginPrincipal.SessionStampClaimType, stamp));
            identity.AddClaim(new Claim(CodeIdClaim, Guid.NewGuid().ToString("N")));
            var principal = new ClaimsPrincipal(identity);
            //リフレッシュトークンは常に出す (要求に offline_access が無いクライアントでも、1 時間ごとにログインし直させない)
            principal.SetScopes(scopes.Append(Scopes.OfflineAccess).ToArray());
            principal.SetResources(state.ResourceUrl(http.Request));
            principal.SetDestinations(claim => claim.Type == CodeIdClaim ? [] : [Destinations.AccessToken]);
            context.SignIn(principal);
        }

        static async ValueTask HandleTokenAsync(OpenIddictServerEvents.HandleTokenRequestContext context, OAuthServerState state)
        {
            var principal = context.Principal;
            if (principal == null) return;
            var http = Http(context.Transaction);

            //発行した後にパスワード変更・停止・失効があれば、認可コードもリフレッシュトークンも使えない
            if (!await state.IsSessionValidAsync(http, principal))
            {
                context.Reject(Errors.InvalidGrant, "The sign-in is no longer valid.");
                return;
            }

            //認可コードは 1 回だけ
            if (context.Request.IsAuthorizationCodeGrantType())
            {
                var cache = http.RequestServices.GetService<IDistributedCache>()
                    ?? throw new InvalidOperationException("The OAuth server needs an IDistributedCache. Register AddDistributedMemoryCache() (single instance) or a shared cache such as Redis (multiple instances).");
                var key = "oauth.code." + principal.FindFirst(CodeIdClaim)?.Value;
                if (await cache.GetAsync(key) != null)
                {
                    context.Reject(Errors.InvalidGrant, "The authorization code has already been used.");
                    return;
                }
                await cache.SetAsync(key, [1], new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = CodeLifetime + TimeSpan.FromMinutes(1) });
            }
        }

        static bool IsConsentFor(ITimeLimitedDataProtector protector, string? token, string binding)
        {
            if (string.IsNullOrEmpty(token)) return false;
            try
            {
                return protector.Unprotect(token) == binding;
            }
            catch (Exception)
            {
                return false;
            }
        }

        static string ToQuery(OpenIddictRequest request)
            => string.Join("&", request.GetParameters()
                .Where(p => p.Key is not ("consent_decision" or "consent_token"))
                .Select(p => $"{Uri.EscapeDataString(p.Key)}={Uri.EscapeDataString((string?)p.Value ?? string.Empty)}"));

        static async Task WriteConsentPageAsync(HttpContext http, OpenIddictRequest request, OAuthClient client, string userName, IReadOnlyList<string> scopes, string consentToken)
        {
            static string E(string? text) => WebUtility.HtmlEncode(text ?? string.Empty);

            var hidden = new StringBuilder();
            foreach (var p in request.GetParameters().Where(p => p.Key is not ("consent_decision" or "consent_token")))
                hidden.Append($"<input type=\"hidden\" name=\"{E(p.Key)}\" value=\"{E((string?)p.Value)}\">");
            hidden.Append($"<input type=\"hidden\" name=\"consent_token\" value=\"{E(consentToken)}\">");

            //クライアントの名前は登録した側が決めた文字 (誰でも名乗れる)。届け先は設定で認めた戻り先だけなので、戻り先を必ず見せる
            var name = string.IsNullOrWhiteSpace(client.Name) ? new Uri(request.RedirectUri!).Host : client.Name;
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
                .sub { color: #4b5563; font-size: .875rem; }
                .buttons { display: flex; gap: .75rem; margin-top: 1.5rem; }
                button { flex: 1; padding: .625rem 1rem; border-radius: .375rem; border: 1px solid #d1d5db; background: #fff; font-size: 1rem; cursor: pointer; }
                button.allow { background: #2563eb; border-color: #2563eb; color: #fff; }
                </style>
                </head>
                <body>
                <main>
                <h1>{{E(Resources.OAuth_ConsentTitle)}}</h1>
                <p>{{E(string.Format(Resources.OAuth_ConsentMessage, name, userName))}}</p>
                <p class="sub">{{E(string.Format(Resources.OAuth_ConsentScope, string.Join(", ", scopes)))}}</p>
                <p class="sub">{{E(string.Format(Resources.OAuth_ConsentRedirect, request.RedirectUri))}}</p>
                <form method="post" action="{{E($"{http.Request.PathBase}/{AuthorizationPath}")}}">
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

        //クライアントの登録 (RFC 7591)。受けるのは戻り先と名前だけ。秘密を持たないクライアントとして登録する
        static async Task RegisterAsync(HttpContext http, OAuthServerState state)
        {
            JsonElement body;
            try
            {
                http.Request.EnableBuffering(MaxRegistrationBytes, MaxRegistrationBytes);
                if (http.Request.ContentLength > MaxRegistrationBytes) throw new JsonException();
                using var document = await JsonDocument.ParseAsync(http.Request.Body, cancellationToken: http.RequestAborted);
                body = document.RootElement.Clone();
                if (body.ValueKind != JsonValueKind.Object) throw new JsonException();
            }
            catch (Exception e) when (e is JsonException or IOException)
            {
                await WriteRegistrationErrorAsync(http, "invalid_client_metadata", "The request body must be a JSON object.");
                return;
            }

            var redirectUris = body.TryGetProperty("redirect_uris", out var uris) && uris.ValueKind == JsonValueKind.Array
                ? uris.EnumerateArray().Select(e => e.ValueKind == JsonValueKind.String ? e.GetString() ?? string.Empty : string.Empty).ToArray()
                : [];
            if (redirectUris.Length == 0 || redirectUris.Any(uri => !state.IsAllowedRedirectUri(uri)))
            {
                await WriteRegistrationErrorAsync(http, "invalid_redirect_uri", "A redirect_uri is not allowed by this server.");
                return;
            }
            var name = body.TryGetProperty("client_name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() ?? string.Empty : string.Empty;
            if (name.Length > 100) name = name[..100];

            var client = new OAuthClient(name, redirectUris);
            var clientId = client.ToClientId(http.RequestServices.GetRequiredService<IDataProtectionProvider>());
            if (OAuthClient.FromClientId(http.RequestServices.GetRequiredService<IDataProtectionProvider>(), clientId) == null)
            {
                //長すぎて使えないクライアント ID は返さない
                await WriteRegistrationErrorAsync(http, "invalid_client_metadata", "The client metadata is too large.");
                return;
            }
            http.Response.StatusCode = StatusCodes.Status201Created;
            http.Response.Headers.CacheControl = "no-store";
            await http.Response.WriteAsJsonAsync(new Dictionary<string, object>
            {
                ["client_id"] = clientId,
                ["client_id_issued_at"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                ["client_name"] = name,
                ["redirect_uris"] = redirectUris,
                ["grant_types"] = new[] { GrantTypes.AuthorizationCode, GrantTypes.RefreshToken },
                ["response_types"] = new[] { ResponseTypes.Code },
                ["token_endpoint_auth_method"] = ClientAuthenticationMethods.None,
            });
        }

        static async Task WriteRegistrationErrorAsync(HttpContext http, string error, string description)
        {
            http.Response.StatusCode = StatusCodes.Status400BadRequest;
            http.Response.Headers.CacheControl = "no-store";
            await http.Response.WriteAsJsonAsync(new Dictionary<string, string> { ["error"] = error, ["error_description"] = description });
        }
    }

    /// <summary>登録時に決まる、認可サーバーの設定と依存。</summary>
    internal sealed class OAuthServerState(OAuthServerSettings settings, Func<HttpContext, LoginAccountStore?> accounts, string signInScheme)
    {
        public OAuthServerSettings Settings { get; } = settings;
        public string SignInScheme { get; } = signInScheme;

        /// <summary>守る口の URL (トークンの宛先)。</summary>
        public string ResourceUrl(HttpRequest request) => OAuthServer.AppUrl(request, Settings.ResourcePath);

        /// <summary>認可要求の resource (トークンを使う先) がこのサーバーの守る口か。指定が無ければ守る口として扱う。</summary>
        public bool IsValidResource(HttpRequest request, string? resource)
            => string.IsNullOrEmpty(resource) || string.Equals(resource.TrimEnd('/'), ResourceUrl(request).TrimEnd('/'), StringComparison.OrdinalIgnoreCase);

        public bool IsAllowedRedirectUri(string uri)
            => Settings.RedirectUris.Contains(uri, StringComparer.Ordinal) || (Settings.AllowLoopbackRedirect && OAuthClient.IsLoopback(uri, out _));

        /// <summary>要求されたスコープのうち発行するもの。要求が無ければ全部。</summary>
        public IReadOnlyList<string> GrantedScopes(IEnumerable<string> requested)
        {
            var granted = Settings.Scopes.Intersect(requested, StringComparer.Ordinal).ToList();
            return granted.Count == 0 ? Settings.Scopes : granted;
        }

        /// <summary>トークンに入れたセッションの印が今のユーザー行と合うか。契約か印の列が無ければ照合しない (Cookie と同じ規則)。</summary>
        public async Task<bool> IsSessionValidAsync(HttpContext http, ClaimsPrincipal principal)
        {
            var store = accounts(http);
            if (store == null || !store.HasSessionStamp) return true;
            return await store.IsSessionValidAsync(LoginPrincipal.GetUserId(principal), LoginPrincipal.GetSessionStamp(principal));
        }
    }
}
