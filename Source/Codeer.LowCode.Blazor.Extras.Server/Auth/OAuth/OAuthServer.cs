using Codeer.LowCode.Blazor.Extras.Server.Jobs;
using Codeer.LowCode.Blazor.Extras.Server.Properties;
using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using OpenIddict.Abstractions;
using OpenIddict.Server;
using OpenIddict.Server.AspNetCore;
using System.Collections.Immutable;
using System.Security.Claims;
using System.Text.Json;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace Codeer.LowCode.Blazor.Extras.Server.Auth.OAuth
{
    /// <summary>
    /// アプリに組み込む OAuth 2.1 の認可サーバー。Cookie を持てない外部のプログラム (MCP のクライアント・ほかのシステムとの連携) が、
    /// アプリのユーザーの権限で口を呼ぶためのアクセストークンを発行する。プロトコルの処理は OpenIddict。
    /// <code>
    /// builder.Services.AddDistributedMemoryCache();   // 複数インスタンスなら共有のキャッシュ
    /// builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    ///     .AddCookie(...)
    ///     .AddOAuthServer(settings,
    ///         [new OAuthResource("/mcp", OAuthResourceKind.Mcp), new OAuthResource("/api/v1", OAuthResourceKind.Rest)],
    ///         http => LoginAccountStore.Create(designData, db), serviceAccounts, http => ApiAccessStore.Create(designData, db));
    /// ...
    /// app.MapOAuthServer();
    /// app.MapXxx("/mcp").RequireAuthorization(OAuthServer.ReadPolicy);   // アクセストークンで守る口
    /// </code>
    /// <para>
    /// 口: 認可 <c>connect/authorize</c> / トークン <c>connect/token</c> / 失効 <c>connect/revoke</c> / クライアントの登録 <c>connect/register</c> /
    /// メタデータ <c>.well-known/oauth-authorization-server</c> と、守る口ごとの <c>.well-known/oauth-protected-resource{Path}</c>。
    /// </para>
    /// <para>
    /// クライアントは 3 種類: 自分で登録する公開クライアント (認可コード + PKCE)、画面で発行したキー
    /// (秘密で認証し、キーの持ち主のユーザーで動く client_credentials)、設定に書いて前もって登録するクライアント
    /// (<see cref="OAuthServerSettings.Clients"/>。鍵か秘密で認証し、サービスアカウントで動く client_credentials か認可コード + PKCE)。
    /// </para>
    /// <para>
    /// 誰が外からつなげるかは、人ごとの許可 (<see cref="ApiAccessStore"/>。ユーザーの行のチェック) で決まる: つなぎ方 (キー・ログイン)、口の種類 (REST・MCP)、書き込み。
    /// 要求のたびに今の値を見るので、チェックを外すと発行済みのトークンも使えなくなる。設定に書いたクライアントは、人ごとの許可ではなく設定の Scopes で決まる。
    /// 人ごとの許可を渡さない・デザインに置いていないアプリでは、ログインできる人は誰でも、全部の口で読み書きできる。
    /// </para>
    /// <para>
    /// ログインは今のログイン画面と Cookie をそのまま使う (未ログインの認可要求はログイン画面へ送り、戻ってから同意画面を出す)。
    /// トークンにはユーザー Id とセッションの印を入れ、口を呼ぶたび・トークンを更新するたびに今のユーザー行と照合する
    /// (パスワード変更・停止・管理者による失効で、発行済みのトークンも使えなくなる。印の列が無い設計では照合しない)。
    /// </para>
    /// <para>
    /// トークンとクライアントの登録は保存しない (DB の表は要らない): どちらも内容を ASP.NET Core の Data Protection で保護したもの
    /// (認証 Cookie と同じ鍵。鍵が失われるとトークンは全部無効になり、クライアントはつなぎ直す)。使用済みと失効の記録だけを <c>IDistributedCache</c> に置く。
    /// </para>
    /// </summary>
    public static class OAuthServer
    {
        /// <summary>アクセストークン (Authorization: Bearer) の認証スキーム。</summary>
        public const string AuthenticationScheme = "OAuthBearer";

        /// <summary><see cref="OAuthScopes.DataRead"/> のあるアクセストークンの要求だけを通す認可ポリシー。守る口に RequireAuthorization で付ける。</summary>
        public const string ReadPolicy = "OAuthRead";

        /// <summary><see cref="OAuthScopes.DataWrite"/> のあるアクセストークンの要求だけを通す認可ポリシー (読むスコープは見ない)。</summary>
        public const string WritePolicy = "OAuthWrite";

        internal const string AuthorizationPath = "connect/authorize";
        internal const string TokenPath = "connect/token";
        internal const string RevocationPath = "connect/revoke";
        internal const string RegistrationPath = "connect/register";
        internal const string ServerMetadataPath = ".well-known/oauth-authorization-server";
        internal const string ResourceMetadataPath = ".well-known/oauth-protected-resource";

        //系列 (1 回の認可から続くトークン全部) の番号。認可コード・リフレッシュトークン・アクセストークンに入れる。認可コードは系列に 1 つなので、その番号も兼ねる
        const string FamilyClaim = "oauth_family";
        //リフレッシュトークン 1 つごとの番号
        const string RefreshIdClaim = "oauth_refresh_id";
        //client_credentials で取ったトークンの、サービスアカウントの名前
        internal const string ServiceAccountClaim = "oauth_service_account";
        //画面で発行したキーで取ったトークンの、秘密と持ち主の指紋
        internal const string ApiAccessClaim = "oauth_api_client";
        //クライアントの表示。トークンには入れず、要求を認証したときに付ける
        internal const string ClientDisplayClaim = "oauth_client_display";
        //認可で実際に使った戻り先。設定から外したら、その戻り先で許可したトークンを止める (クライアントがほかの戻り先を持っていても)
        internal const string RedirectUriClaim = "oauth_redirect_uri";
        //認証を通したときのクライアント (トークンの口の処理へ持ち越す)
        const string AuthenticatedClientProperty = "oauth_authenticated_client";

        static readonly TimeSpan CodeLifetime = TimeSpan.FromMinutes(5);
        const int MaxRegistrationBytes = 16 * 1024;

        /// <summary>
        /// 認可サーバーとアクセストークンの認証スキーム・認可ポリシーを登録する。設定の誤りは例外。IDistributedCache の登録が要る。
        /// </summary>
        /// <param name="builder">認証の登録。</param>
        /// <param name="settings">設定。</param>
        /// <param name="resources">アクセストークンで守る口。</param>
        /// <param name="accounts">ユーザーの表 (Cookie の OnValidatePrincipal に渡しているものと同じ。契約が無ければ null)。セッションの印の照合と、サービスアカウントのユーザーを探すのに使う。</param>
        /// <param name="serviceAccounts">サービスアカウント (appsettings の ServiceAccounts)。設定の Clients が名前で指す。</param>
        /// <param name="apiAccess">人ごとの許可 (<see cref="ApiAccessStore.Create"/>)。渡さない・null を返すなら、人ごとには絞らない (キーは使えない)。</param>
        /// <param name="signInScheme">ログイン済みかを見る Cookie のスキーム。</param>
        public static AuthenticationBuilder AddOAuthServer(this AuthenticationBuilder builder, OAuthServerSettings settings, IReadOnlyList<OAuthResource> resources,
            Func<HttpContext, LoginAccountStore?> accounts, IReadOnlyList<ServiceAccount>? serviceAccounts = null,
            Func<HttpContext, ApiAccessStore?>? apiAccess = null, string signInScheme = CookieAuthenticationDefaults.AuthenticationScheme)
        {
            var services = builder.Services;
            var state = new OAuthServerState(settings, resources, accounts, serviceAccounts ?? [], apiAccess, signInScheme);
            services.AddSingleton(state);
            services.AddDataProtection();

            services.AddOpenIddict()
                .AddServer(options =>
                {
                    options.SetAuthorizationEndpointUris(AuthorizationPath)
                        .SetTokenEndpointUris(TokenPath)
                        .SetRevocationEndpointUris(RevocationPath)
                        .SetConfigurationEndpointUris(ServerMetadataPath, ".well-known/openid-configuration");
                    options.AllowAuthorizationCodeFlow().AllowRefreshTokenFlow();
                    if (apiAccess != null || state.Clients.Any(c => c.ActsAsUser)) options.AllowClientCredentialsFlow();
                    options.RequireProofKeyForCodeExchange();
                    //検証の値は S256 だけ (そのまま送る plain は受けない)
                    options.Configure(o => o.CodeChallengeMethods.Remove(CodeChallengeMethods.Plain));
                    options.RegisterScopes([.. OAuthGrant.All.Scopes, Scopes.OfflineAccess]);
                    //スコープと宛先 (resource) は自前で見る: 出せるスコープと宛先はクライアントと人ごとの許可で決まり、宛先の URL はリクエストのホストで決まる。
                    //OpenIddict の検査は、知らないスコープが 1 つでもあれば要求の全体を断る・形の悪い resource を invalid_target で返さない
                    options.DisableResourceValidation();
                    options.RemoveEventHandler(OpenIddictServerHandlers.Authentication.ValidateScopes.Descriptor);
                    options.RemoveEventHandler(OpenIddictServerHandlers.Authentication.ValidateResourceParameter.Descriptor);
                    options.RemoveEventHandler(OpenIddictServerHandlers.Exchange.ValidateScopes.Descriptor);
                    //更新の要求に、認可のときに頼んだスコープを (出なかったものも) そのまま付け直すクライアントがある。出るのは認可したものとの共通部分だけ
                    options.RemoveEventHandler(OpenIddictServerHandlers.Exchange.ValidateGrantedScopes.Descriptor);
                    options.RemoveEventHandler(OpenIddictServerHandlers.Exchange.ValidateResourceParameter.Descriptor);
                    options.SetAuthorizationCodeLifetime(CodeLifetime);
                    options.SetAccessTokenLifetime(state.AccessTokenLifetime);
                    options.SetRefreshTokenLifetime(state.RefreshTokenLifetime);

                    //クライアントとトークンを保存しない (クライアントの検証は下のハンドラ、トークンは内容を保護したもの)
                    options.EnableDegradedMode();
                    options.UseDataProtection();
                    //ID トークン用の鍵 (発行しないが登録は要る)。アクセストークン・リフレッシュトークン・認可コードは Data Protection の鍵
                    options.AddEphemeralEncryptionKey().AddEphemeralSigningKey();
                    options.UseAspNetCore();

                    options.AddEventHandler<OpenIddictServerEvents.ValidateAuthorizationRequestContext>(b => b.UseInlineHandler(async context =>
                    {
                        var client = await state.FindClientAsync(Http(context.Transaction), context.ClientId);
                        if (client == null) context.Reject(Errors.InvalidClient, "The client is not registered.");
                        else if (!client.HasRedirectUri(context.RedirectUri)) context.Reject(Errors.InvalidRequest, "The redirect_uri is not registered for the client.");
                        //登録の後で設定から外した戻り先には送らない (クライアント ID は保存していないので、外した時点で止める所はここ)
                        else if (!state.IsAllowedRedirectUri(client, context.RedirectUri!)) context.Reject(Errors.InvalidRequest, "The redirect_uri is not allowed by this server.");
                    }));
                    //クライアントの認証は、OpenIddict が証明の JWT を断る前に行う
                    options.AddEventHandler<OpenIddictServerEvents.ProcessAuthenticationContext>(b => b
                        .UseInlineHandler(context => OAuthClientAuthentication.HandleAsync(context, state))
                        .SetOrder(OpenIddictServerHandlers.ValidateRequiredTokens.Descriptor.Order + 500));
                    options.AddEventHandler<OpenIddictServerEvents.HandleAuthorizationRequestContext>(b => b.UseInlineHandler(context => HandleAuthorizationAsync(context, state)));
                    options.AddEventHandler<OpenIddictServerEvents.HandleTokenRequestContext>(b => b.UseInlineHandler(context => HandleTokenAsync(context, state)));
                    options.AddEventHandler<OpenIddictServerEvents.ProcessSignInContext>(b => b
                        .UseInlineHandler(context => NarrowAccessToken(context, state))
                        .SetOrder(OpenIddictServerHandlers.PrepareAccessTokenPrincipal.Descriptor.Order + 500));
                    options.AddEventHandler<OpenIddictServerEvents.HandleRevocationRequestContext>(b => b.UseInlineHandler(context => HandleRevocationAsync(context, state)));
                    options.AddEventHandler<OpenIddictServerEvents.HandleConfigurationRequestContext>(b => b.UseInlineHandler(context =>
                    {
                        AttachMetadata(context, state);
                        return default;
                    }).SetOrder(int.MaxValue)); //OpenIddict が入れた後に直す
                })
                .AddValidation(options =>
                {
                    options.UseLocalServer();
                    options.UseDataProtection();
                    //トークンはヘッダーだけで受ける (URL に載せるとログや履歴に残る)
                    options.UseAspNetCore().DisableAccessTokenExtractionFromBodyForm().DisableAccessTokenExtractionFromQueryString();
                });

            builder.AddScheme<AuthenticationSchemeOptions, OAuthBearerHandler>(AuthenticationScheme, null);
            services.AddAuthorizationBuilder()
                .AddPolicy(ReadPolicy, policy => policy.AddAuthenticationSchemes(AuthenticationScheme).RequireAuthenticatedUser().AddRequirements(new OAuthScopeRequirement(OAuthScopes.DataRead)))
                .AddPolicy(WritePolicy, policy => policy.AddAuthenticationSchemes(AuthenticationScheme).RequireAuthenticatedUser().AddRequirements(new OAuthScopeRequirement(OAuthScopes.DataWrite)));
            return builder;
        }

        /// <summary>クライアントの登録の口と、守る口ごとのメタデータ (どの認可サーバーのトークンを受けるか) を出す。</summary>
        public static void MapOAuthServer(this IEndpointRouteBuilder endpoints)
        {
            var state = endpoints.ServiceProvider.GetRequiredService<OAuthServerState>();
            OAuthTokenStore.GetCache(endpoints.ServiceProvider);
            if (state.CanRegisterClients) endpoints.MapPost(RegistrationPath, context => RegisterAsync(context, state));
            foreach (var resource in state.Resources)
            {
                RequestDelegate metadata = context => context.Response.WriteAsJsonAsync(new Dictionary<string, object>
                {
                    ["resource"] = OAuthServerState.ResourceUrl(context.Request, resource),
                    ["authorization_servers"] = new[] { AppUrl(context.Request, string.Empty) },
                    ["scopes_supported"] = OAuthGrant.All.Scopes,
                    ["bearer_methods_supported"] = new[] { "header" },
                });
                endpoints.MapGet(ResourceMetadataPath + resource.Path, metadata);
                if (state.Resources.Count == 1) endpoints.MapGet(ResourceMetadataPath, metadata);
            }
        }

        /// <summary>
        /// アクセストークンで認証された要求の、クライアントの表示 (監査に残す)。前もって登録したクライアントはクライアント ID、
        /// 自分で登録したクライアントは名乗った名前と戻り先のホスト ("Claude (claude.ai)")。アクセストークンの要求でなければ null。
        /// </summary>
        public static string? GetClient(ClaimsPrincipal? user) => user?.FindFirst(ClientDisplayClaim)?.Value;

        /// <summary>アクセストークンで認証された要求で、そのスコープが効くか。アクセストークンの要求でなければ false。</summary>
        internal static bool HasScope(ClaimsPrincipal user, string scope) => GetClient(user) != null && user.HasScope(scope);

        internal static string? GetFamily(ClaimsPrincipal principal)
        {
            var family = principal.GetClaim(FamilyClaim);
            return string.IsNullOrEmpty(family) ? null : family;
        }

        //アプリのルートからの URL (リクエストのスキーム・ホスト・PathBase から)
        internal static string AppUrl(HttpRequest request, string path)
            => $"{request.Scheme}://{request.Host}{request.PathBase}/{path.TrimStart('/')}";

        internal static HttpContext Http(OpenIddictServerTransaction transaction)
            => transaction.GetHttpRequest()?.HttpContext ?? throw new InvalidOperationException("The OAuth server needs an HTTP request.");

        internal static void SetAuthenticatedClient(OpenIddictServerTransaction transaction, OAuthClient client) => transaction.Properties[AuthenticatedClientProperty] = client;

        static OAuthClient? GetAuthenticatedClient(OpenIddictServerTransaction transaction) => transaction.Properties.TryGetValue(AuthenticatedClientProperty, out var client) ? client as OAuthClient : null;

        static IDataProtectionProvider Protection(HttpContext http) => http.RequestServices.GetRequiredService<IDataProtectionProvider>();

        static void AttachMetadata(OpenIddictServerEvents.HandleConfigurationRequestContext context, OAuthServerState state)
        {
            //ID トークンは出さないので openid は載せない
            context.Scopes.Remove(Scopes.OpenId);
            if (state.CanRegisterClients) context.Metadata["registration_endpoint"] = AppUrl(Http(context.Transaction).Request, RegistrationPath);

            var methods = new List<string>();
            if (state.CanRegisterClients) methods.Add(ClientAuthenticationMethods.None);
            var usesKeys = state.UsesApiKeys(Http(context.Transaction));
            if (!usesKeys && !state.Clients.Any(c => c.ActsAsUser)) context.GrantTypes.Remove(GrantTypes.ClientCredentials);
            if (usesKeys || state.Clients.Any(c => c.HasSecrets)) methods.AddRange([ClientAuthenticationMethods.ClientSecretBasic, ClientAuthenticationMethods.ClientSecretPost]);
            var useKeys = state.Clients.Any(c => c.Keys.Count != 0);
            if (useKeys) methods.Add(ClientAuthenticationMethods.PrivateKeyJwt);
            foreach (var supported in new[] { context.TokenEndpointAuthenticationMethods, context.RevocationEndpointAuthenticationMethods })
            {
                supported.Clear();
                supported.UnionWith(methods);
            }
            if (!useKeys) return;
            var algorithms = OAuthClientAuthentication.SigningAlgorithms.ToImmutableArray<string?>();
            context.Metadata["token_endpoint_auth_signing_alg_values_supported"] = algorithms;
            context.Metadata["revocation_endpoint_auth_signing_alg_values_supported"] = algorithms;
        }

        static async ValueTask HandleAuthorizationAsync(OpenIddictServerEvents.HandleAuthorizationRequestContext context, OAuthServerState state)
        {
            var http = Http(context.Transaction);
            var request = context.Request;
            var client = (await state.FindClientAsync(http, request.ClientId))!;

            var resources = state.FindRequestedResources(http.Request, request);
            if (resources == null)
            {
                context.Reject(Errors.InvalidTarget, "The resource is not served by this server.");
                return;
            }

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

            //その人に認めている口とスコープだけを出す
            var grant = await state.FindGrantAsync(http, client, userId);
            resources = grant == null ? [] : resources.Where(grant.Allows).ToList();
            if (grant == null || resources.Count == 0)
            {
                context.Reject(Errors.AccessDenied, "The user is not allowed to connect. Ask the administrator of the application to allow the access.");
                return;
            }
            var scopes = grant.IssuedScopes(request.GetScopes());
            if (scopes.Count == 0)
            {
                context.Reject(Errors.InvalidScope, "None of the requested scopes can be issued.");
                return;
            }
            var resourceUrls = resources.Select(r => OAuthServerState.ResourceUrl(http.Request, r)).ToArray();

            var decision = (string?)request["consent_decision"];
            if (!HttpMethods.IsPost(http.Request.Method) || string.IsNullOrEmpty(decision)
                || !OAuthConsentPage.IsValidToken(Protection(http), (string?)request["consent_token"], userId, request, resourceUrls, scopes))
            {
                await OAuthConsentPage.WriteAsync(http, request, client, LoginPrincipal.GetDisplayName(login.Principal), scopes,
                    OAuthConsentPage.CreateToken(Protection(http), userId, request, resourceUrls, scopes));
                context.HandleRequest();
                return;
            }
            if (decision != "allow")
            {
                context.Reject(Errors.AccessDenied, "The user denied the request.");
                return;
            }

            //リフレッシュトークンは常に出す (要求に offline_access が無いクライアントでも、1 時間ごとにログインし直させない)
            context.SignIn(CreatePrincipal(userId, LoginPrincipal.GetDisplayName(login.Principal), LoginPrincipal.GetSessionStamp(login.Principal),
                resourceUrls, scopes.Append(Scopes.OfflineAccess), redirectUri: request.RedirectUri));
        }

        //トークンに入れるユーザー。守る口では Cookie と同じ形で読める (LoginPrincipal.GetUserId)
        static ClaimsPrincipal CreatePrincipal(string userId, string displayName, string? sessionStamp, IEnumerable<string> resourceUrls, IEnumerable<string> scopes, OAuthRegisteredClient? actingClient = null, string? redirectUri = null)
        {
            var identity = new ClaimsIdentity(TokenValidationParameters.DefaultAuthenticationType, ClaimTypes.Name, ClaimTypes.Role);
            identity.AddClaim(new Claim(Claims.Subject, userId));
            identity.AddClaim(new Claim(ClaimTypes.NameIdentifier, userId));
            identity.AddClaim(new Claim(ClaimTypes.Name, displayName));
            if (!string.IsNullOrEmpty(sessionStamp)) identity.AddClaim(new Claim(LoginPrincipal.SessionStampClaimType, sessionStamp));
            if (actingClient?.Stamp is { } stamp) identity.AddClaim(new Claim(ApiAccessClaim, stamp));
            else if (actingClient != null) identity.AddClaim(new Claim(ServiceAccountClaim, actingClient.ServiceAccount));
            if (!string.IsNullOrEmpty(redirectUri)) identity.AddClaim(new Claim(RedirectUriClaim, redirectUri));
            identity.AddClaim(new Claim(FamilyClaim, Guid.NewGuid().ToString("N")));
            var principal = new ClaimsPrincipal(identity);
            principal.SetScopes(scopes);
            principal.SetResources(resourceUrls);
            principal.SetDestinations(_ => [Destinations.AccessToken]);
            return principal;
        }

        static async ValueTask HandleTokenAsync(OpenIddictServerEvents.HandleTokenRequestContext context, OAuthServerState state)
        {
            if (context.Request.IsClientCredentialsGrantType())
            {
                await HandleClientCredentialsAsync(context, state);
                return;
            }
            var http = Http(context.Transaction);
            var principal = context.Principal;
            if (principal == null || GetFamily(principal) is not { } family)
            {
                context.Reject(Errors.InvalidGrant, "The token is not valid.");
                return;
            }
            //認可で使った戻り先を設定から外したら、その認可コードもリフレッシュトークンも使えない
            if (GetAuthenticatedClient(context.Transaction) is not { } client || !state.IsGrantAllowed(client, principal))
            {
                context.Reject(Errors.InvalidGrant, "The redirect_uri used for the authorization is no longer allowed.");
                return;
            }

            //ログインでのアクセスを止められた人には、認可コードもリフレッシュトークンも使わせない (口の種類と書き込みは、口を呼ぶたびに今の値で見る)
            if (await state.FindGrantAsync(http, client, LoginPrincipal.GetUserId(principal)) == null)
            {
                context.Reject(Errors.InvalidGrant, "The user is no longer allowed to connect.");
                return;
            }

            //宛先は、認可された口の中から絞れるだけ
            var resources = state.FindRequestedResources(http.Request, context.Request);
            if (resources == null || (context.Request.GetResources().Length != 0 && !principal.HasResource(OAuthServerState.ResourceUrl(http.Request, resources[0]))))
            {
                context.Reject(Errors.InvalidTarget, "The resource was not authorized.");
                return;
            }

            var requestedScopes = context.Request.GetScopes();
            if (requestedScopes.Length != 0 && !requestedScopes.Any(s => s != Scopes.OfflineAccess && principal.HasScope(s)))
            {
                context.Reject(Errors.InvalidScope, "None of the requested scopes were authorized.");
                return;
            }

            //発行した後にパスワード変更・停止・失効があれば、認可コードもリフレッシュトークンも使えない
            if (!await state.IsSessionValidAsync(http, principal))
            {
                context.Reject(Errors.InvalidGrant, "The sign-in is no longer valid.");
                return;
            }
            if (await OAuthTokenStore.IsFamilyRevokedAsync(http, family))
            {
                context.Reject(Errors.InvalidGrant, "The token has been revoked.");
                return;
            }

            //認可コードは 1 回だけ、リフレッシュトークンも 1 回 (直後のやり直しは通す)。使い済みのものが来たら、どちらかが盗んだものなので、その認可から続くトークンを全部無効にする
            //次のリフレッシュトークンの番号。やり直しには最初に出した番号を付け直す (別の番号にすると、盗まれた系列が検知されないまま 2 本に分かれる)
            string? nextRefreshId;
            if (context.Request.IsAuthorizationCodeGrantType())
                nextRefreshId = await OAuthTokenStore.TryUseOnceAsync(http, "code", family, CodeLifetime) ? Guid.NewGuid().ToString("N") : null;
            else
                nextRefreshId = principal.GetClaim(RefreshIdClaim) is { Length: > 0 } refreshId ? await state.Tokens.UseRefreshTokenAsync(http, refreshId, state.GetUtcNow(http)) : null;
            if (nextRefreshId == null)
            {
                await state.Tokens.RevokeFamilyAsync(http, family);
                context.Reject(Errors.InvalidGrant, "The authorization code or refresh token has already been used.");
                return;
            }
            principal.SetClaim(RefreshIdClaim, nextRefreshId);
        }

        //サーバー間連携 (client_credentials)。クライアントの認証は済んでいて、登録で決めたユーザーとして動く
        static async ValueTask HandleClientCredentialsAsync(OpenIddictServerEvents.HandleTokenRequestContext context, OAuthServerState state)
        {
            var http = Http(context.Transaction);
            //画面で発行したキーは、認証の直後に許可を外される・持ち主が削除されることがある
            if ((await state.FindClientAsync(http, context.Request.ClientId))?.Registered is not { ActsAsUser: true } registered)
            {
                context.Reject(Errors.InvalidClient, "The client is not registered.");
                return;
            }
            //認証の後に秘密を作り直されていたら、古い秘密で通った要求に新しい印のトークンを出さない
            if (GetAuthenticatedClient(context.Transaction)?.Registered is not { } authenticated || authenticated.Stamp != registered.Stamp)
            {
                context.Reject(Errors.InvalidClient, "The client credentials are not valid.");
                return;
            }
            var resources = state.FindRequestedResources(http.Request, context.Request)?.Where(registered.Grant.Allows).ToList();
            if (resources == null || resources.Count == 0)
            {
                context.Reject(Errors.InvalidTarget, "The resource is not served by this server, or the client is not allowed to use it.");
                return;
            }
            var scopes = registered.Grant.IssuedScopes(context.Request.GetScopes());
            if (scopes.Count == 0)
            {
                context.Reject(Errors.InvalidScope, "None of the requested scopes can be issued.");
                return;
            }
            var account = await state.FindActingUserAsync(http, registered);
            if (account == null)
            {
                context.Reject(Errors.InvalidGrant, "The user of the client is not available.");
                return;
            }
            //リフレッシュトークンは出さない (offline_access を入れない)。クライアントはいつでも取り直せる
            context.SignIn(CreatePrincipal(account.UserId, account.DisplayName, account.SessionStamp, resources.Select(r => OAuthServerState.ResourceUrl(http.Request, r)), scopes, registered));
        }

        //トークンの要求に宛先 (resource) があれば、アクセストークンの宛先をその口に絞る (リフレッシュトークンは認可された全部のまま)
        static ValueTask NarrowAccessToken(OpenIddictServerEvents.ProcessSignInContext context, OAuthServerState state)
        {
            if (context.EndpointType != OpenIddictServerEndpointType.Token || context.AccessTokenPrincipal is not { } principal) return default;
            if (context.Request.GetResources().Length == 0) return default;
            var http = Http(context.Transaction);
            var resource = state.FindRequestedResources(http.Request, context.Request)!.Single();
            principal.SetAudiences(OAuthServerState.ResourceUrl(http.Request, resource));
            return default;
        }

        //トークンの失効 (RFC 7009)。トークンの持ち主のクライアントかは OpenIddict が見ている (違えば・知らないトークンなら、ここに来ずに 200)
        static async ValueTask HandleRevocationAsync(OpenIddictServerEvents.HandleRevocationRequestContext context, OAuthServerState state)
        {
            if (context.GenericTokenPrincipal is not { } principal || !principal.HasPresenter(context.Request.ClientId!)) return;
            if (GetFamily(principal) is { } family) await state.Tokens.RevokeFamilyAsync(Http(context.Transaction), family);
        }

        static string ToQuery(OpenIddictRequest request)
            => string.Join("&", request.GetParameters()
                .Where(p => p.Key is not ("consent_decision" or "consent_token"))
                .Select(p => $"{Uri.EscapeDataString(p.Key)}={Uri.EscapeDataString((string?)p.Value ?? string.Empty)}"));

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
            //使える環境ごとの戻り先をまとめて登録するクライアントがある。認める戻り先だけを登録し、応答で知らせる
            redirectUris = redirectUris.Where(uri => state.IsAllowedRedirectUri(uri)).ToArray();
            if (redirectUris.Length == 0)
            {
                await WriteRegistrationErrorAsync(http, "invalid_redirect_uri", "None of the redirect_uris are allowed by this server.");
                return;
            }
            var name = body.TryGetProperty("client_name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() ?? string.Empty : string.Empty;
            name = new string(name.Where(c => !char.IsControl(c)).Take(100).ToArray());

            var protection = http.RequestServices.GetRequiredService<IDataProtectionProvider>();
            var clientId = OAuthDynamicClientId.Create(protection, name, redirectUris);
            if (OAuthDynamicClientId.Read(protection, clientId) == null)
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
    internal sealed class OAuthServerState
    {
        readonly Func<HttpContext, LoginAccountStore?> _accounts;
        readonly IReadOnlyList<ServiceAccount> _serviceAccounts;
        readonly Func<HttpContext, ApiAccessStore?>? _apiAccess;
        readonly IReadOnlyDictionary<string, OAuthRegisteredClient> _clients;

        public OAuthServerSettings Settings { get; }
        public IReadOnlyList<OAuthResource> Resources { get; }
        public IEnumerable<OAuthRegisteredClient> Clients => _clients.Values;
        public string SignInScheme { get; }
        public TimeSpan AccessTokenLifetime { get; }
        public TimeSpan RefreshTokenLifetime { get; }
        public OAuthTokenStore Tokens { get; }

        public OAuthServerState(OAuthServerSettings settings, IReadOnlyList<OAuthResource> resources, Func<HttpContext, LoginAccountStore?> accounts, IReadOnlyList<ServiceAccount> serviceAccounts,
            Func<HttpContext, ApiAccessStore?>? apiAccess, string signInScheme)
        {
            Settings = settings;
            Resources = CheckResources(resources);
            _accounts = accounts;
            _serviceAccounts = [.. serviceAccounts];
            _apiAccess = apiAccess;
            _clients = OAuthRegisteredClient.Create(settings.Clients, _serviceAccounts);
            SignInScheme = signInScheme;
            AccessTokenLifetime = TimeSpan.FromMinutes(settings.AccessTokenMinutes);
            RefreshTokenLifetime = TimeSpan.FromDays(settings.RefreshTokenDays);
            Tokens = new OAuthTokenStore(RefreshTokenLifetime, AccessTokenLifetime);
        }

        static IReadOnlyList<OAuthResource> CheckResources(IReadOnlyList<OAuthResource> resources)
        {
            var normalized = resources.Select(r => r with { Path = r.Path.TrimEnd('/') }).ToList();
            if (normalized.Count == 0 || normalized.Any(r => !r.Path.StartsWith('/'))
                || normalized.Select(r => r.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() != normalized.Count)
                throw new InvalidOperationException(Properties.Resources.OAuth_ResourceSettingError);
            return normalized;
        }

        public DateTimeOffset GetUtcNow(HttpContext http) => (http.RequestServices.GetService<TimeProvider>() ?? TimeProvider.System).GetUtcNow();

        /// <summary>自分で登録するクライアントを受けるか (戻り先を 1 つも認めない設定では登録できない)。</summary>
        public bool CanRegisterClients => Settings.RedirectUris.Length != 0 || Settings.AllowLoopbackRedirect;

        /// <summary>守る口の URL (トークンの宛先)。</summary>
        public static string ResourceUrl(HttpRequest request, OAuthResource resource) => OAuthServer.AppUrl(request, resource.Path);

        /// <summary>要求のパスを守る口 (セグメント単位の前方一致で、最も長いもの)。無ければ null。</summary>
        public OAuthResource? FindResource(PathString path)
            => Resources.Where(r => path.StartsWithSegments(r.Path)).MaxBy(r => r.Path.Length);

        /// <summary>要求の resource (トークンを使う先) が指す口。指定が無ければ全部の口。知らない口か、複数の指定なら null。</summary>
        public IReadOnlyList<OAuthResource>? FindRequestedResources(HttpRequest request, OpenIddictRequest parameters)
        {
            var requested = parameters.GetResources();
            if (requested.Length == 0) return Resources;
            if (requested.Length != 1) return null;
            var resource = Resources.FirstOrDefault(r => string.Equals(requested[0].TrimEnd('/'), ResourceUrl(request, r), StringComparison.OrdinalIgnoreCase));
            return resource == null ? null : [resource];
        }

        /// <summary>
        /// そのクライアントと、(人がログインして許可する流れなら) その人に、今認めている範囲。認めていなければ null。
        /// 前もって登録したクライアントは登録の内容 (設定の Scopes・キーの持ち主の許可)。自分で登録したクライアントは、その人の許可のうちログインでのアクセス
        /// (人ごとの許可を使わないアプリでは、全部)。
        /// </summary>
        public async Task<OAuthGrant?> FindGrantAsync(HttpContext http, OAuthClient client, string? userId)
        {
            if (client.Registered is { } registered) return registered.Grant;
            if (_apiAccess?.Invoke(http) is not { } store) return OAuthGrant.All;
            return !string.IsNullOrEmpty(userId) && await store.FindByUserIdAsync(userId) is { AllowLogin: true } access ? OAuthGrant.Of(access) : null;
        }

        /// <summary>画面で発行したキーを受けるアプリか (人ごとの許可をデザインに置いてあり、キーを使う設定)。</summary>
        public bool UsesApiKeys(HttpContext http) => _apiAccess?.Invoke(http)?.UsesKey == true;

        /// <summary>クライアント ID のクライアント。前もって登録したもの (設定・画面で発行したキー) か、自分で登録したもの。無ければ null。</summary>
        public async Task<OAuthClient?> FindClientAsync(HttpContext http, string? clientId)
        {
            if (string.IsNullOrEmpty(clientId)) return null;
            if (_clients.TryGetValue(clientId, out var registered)) return registered.Client;
            if (ApiAccessStore.IsClientId(clientId))
                //キーでのアクセスを許していない人のキーは、無いものとして扱う
                return _apiAccess?.Invoke(http) is { } store && await store.FindByClientIdAsync(clientId) is { AllowKey: true, SecretHash: { } secretHash } access
                    ? new OAuthRegisteredClient(access, secretHash).Client : null;
            return OAuthDynamicClientId.Read(http.RequestServices.GetRequiredService<IDataProtectionProvider>(), clientId);
        }

        /// <summary>自分で登録するクライアントに認める戻り先か。</summary>
        public bool IsAllowedRedirectUri(string uri)
            => Settings.RedirectUris.Contains(uri, StringComparer.Ordinal) || (Settings.AllowLoopbackRedirect && OAuthClient.IsLoopback(uri, out _));

        public bool IsAllowedRedirectUri(OAuthClient client, string uri) => client.Registered != null || IsAllowedRedirectUri(uri);

        /// <summary>人がログインして許可する流れ (認可コード・トークンの更新) を使えるクライアントか。戻り先を設定から全部外されたものは使えない。</summary>
        public bool IsSignInAllowed(OAuthClient client)
            => client.Registered != null ? client.RedirectUris.Length != 0 : client.RedirectUris.Any(IsAllowedRedirectUri);

        /// <summary>
        /// 発行済みのトークンの取り方を、そのクライアントに今も認めているか。人が許可したトークンは、認可で使った戻り先を今も認めているか
        /// (戻り先を持たないトークンは通さない)。
        /// </summary>
        public bool IsGrantAllowed(OAuthClient client, ClaimsPrincipal principal)
            => principal.GetClaim(OAuthServer.ApiAccessClaim) is { Length: > 0 } stamp ? stamp == client.Registered?.Stamp
                : principal.GetClaim(OAuthServer.ServiceAccountClaim) is { Length: > 0 } serviceAccount
                ? string.Equals(serviceAccount, client.Registered?.ServiceAccount, StringComparison.OrdinalIgnoreCase)
                : principal.GetClaim(OAuthServer.RedirectUriClaim) is { Length: > 0 } redirectUri && client.HasRedirectUri(redirectUri) && IsAllowedRedirectUri(client, redirectUri);

        /// <summary>
        /// そのクライアントが動くユーザー。画面で発行したキーは持ち主の Id で、設定に書いたものはサービスアカウントの名前で引く (引き方はジョブと同じ)。
        /// 見つからない・停止中なら null。
        /// </summary>
        public async Task<LoginAccount?> FindActingUserAsync(HttpContext http, OAuthRegisteredClient client)
        {
            var store = _accounts(http);
            if (client.UserId is { } userId) return store == null ? new LoginAccount(userId, userId, userId) : await store.SignInByUserIdAsync(userId);

            var loginName = ServiceAccount.FindLoginName(_serviceAccounts, client.ServiceAccount);
            if (string.IsNullOrEmpty(loginName)) return null;
            return store == null ? new LoginAccount(loginName, loginName, loginName) : await store.SignInByLoginNameAsync(loginName);
        }

        /// <summary>トークンに入れたセッションの印が今のユーザー行と合うか。契約か印の列が無ければ照合しない (Cookie と同じ規則)。</summary>
        public async Task<bool> IsSessionValidAsync(HttpContext http, ClaimsPrincipal principal)
        {
            var store = _accounts(http);
            if (store == null || !store.HasSessionStamp) return true;
            return await store.IsSessionValidAsync(LoginPrincipal.GetUserId(principal), LoginPrincipal.GetSessionStamp(principal));
        }
    }
}
