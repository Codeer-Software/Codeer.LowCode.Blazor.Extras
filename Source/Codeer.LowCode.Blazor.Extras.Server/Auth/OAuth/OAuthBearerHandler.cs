using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenIddict.Abstractions;
using OpenIddict.Validation.AspNetCore;
using System.Security.Claims;
using System.Text.Encodings.Web;

namespace Codeer.LowCode.Blazor.Extras.Server.Auth.OAuth
{
    /// <summary>
    /// アクセストークン (Authorization: Bearer) の認証。トークンの検証は OpenIddict、その上で要求のたびに次を見る:
    /// 宛先 (この口のためのトークンか)・クライアント (今も使えるか)・系列 (失効していないか)・セッションの印 (発行した後にパスワード変更・停止・失効が無いか)。
    /// その上で、人ごとの許可 (つなぎ方・この口の種類) を今の値で確かめ、渡すスコープを、トークンのスコープのうち今認めているものだけにする。
    /// 認証できない要求には 401 と、認可サーバーの場所を書いたメタデータの URL を返す (クライアントはそこからログインへ進む)。
    /// </summary>
    internal sealed class OAuthBearerHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.Authorization.ToString().StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return AuthenticateResult.NoResult();

            //OpenIddict の検証は、認証のミドルウェアが要求の始めに準備したものを使う。それより前に呼ばれたとき (監査ログ) はここで準備する
            if (Context.Features.Get<OpenIddictValidationAspNetCoreFeature>() == null
                && await Context.RequestServices.GetRequiredService<IAuthenticationHandlerProvider>().GetHandlerAsync(Context, OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme) is IAuthenticationRequestHandler validation)
            {
                await validation.HandleRequestAsync();
            }
            var result = await Context.AuthenticateAsync(OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme);
            if (!result.Succeeded || result.Principal == null) return AuthenticateResult.Fail("The access token is not valid.");

            var state = Context.RequestServices.GetRequiredService<OAuthServerState>();
            var principal = result.Principal;
            var resource = state.FindResource(Request.Path);
            if (resource == null)
            {
                Logger.LogError("The endpoint {Path} is protected by an OAuth policy, but it is not under any OAuthResource passed to AddOAuthServer.", Request.Path);
                return AuthenticateResult.Fail("The endpoint is not a resource of the OAuth server.");
            }
            if (!principal.HasAudience(OAuthServerState.ResourceUrl(Request, resource))) return AuthenticateResult.Fail("The access token was not issued for this resource.");
            var client = await state.FindClientAsync(Context, principal.GetClaim(OpenIddictConstants.Claims.ClientId));
            if (client == null || !state.IsGrantAllowed(client, principal)) return AuthenticateResult.Fail("The client is no longer registered.");
            var family = OAuthServer.GetFamily(principal);
            if (family == null || await OAuthTokenStore.IsFamilyRevokedAsync(Context, family)) return AuthenticateResult.Fail("The access token has been revoked.");
            if (!await state.IsSessionValidAsync(Context, principal)) return AuthenticateResult.Fail("The sign-in is no longer valid.");

            var grant = await state.FindGrantAsync(Context, client, LoginPrincipal.GetUserId(principal));
            if (grant == null || !grant.Allows(resource)) return AuthenticateResult.Fail("The access is not allowed for the user.");

            principal.SetScopes(grant.Scopes.Intersect(principal.GetScopes(), StringComparer.Ordinal));
            ((ClaimsIdentity)principal.Identity!).AddClaim(new Claim(OAuthServer.ClientDisplayClaim, client.GetDisplay(principal.GetClaim(OAuthServer.RedirectUriClaim))));
            return AuthenticateResult.Success(new AuthenticationTicket(principal, Scheme.Name));
        }

        protected override async Task HandleChallengeAsync(AuthenticationProperties properties)
        {
            var result = await HandleAuthenticateOnceAsync();
            Response.StatusCode = StatusCodes.Status401Unauthorized;
            Response.Headers.WWWAuthenticate = Challenge(result.Failure == null ? null : "error=\"invalid_token\"");
        }

        protected override async Task HandleForbiddenAsync(AuthenticationProperties properties)
        {
            Response.StatusCode = StatusCodes.Status403Forbidden;
            //スコープが足りないときだけ理由を書く (ほかの条件で断った要求は、スコープを取り直しても通らない)
            var required = await OAuthScopeRequirement.GetRequiredScopesAsync(Context);
            if (required.All(scope => OAuthServer.HasScope(Context.User, scope))) return;
            Response.Headers.WWWAuthenticate = Challenge($"error=\"insufficient_scope\", scope=\"{string.Join(" ", required)}\"");
        }

        string Challenge(string? error)
        {
            var resource = Context.RequestServices.GetRequiredService<OAuthServerState>().FindResource(Request.Path);
            var metadata = resource == null ? null : $"resource_metadata=\"{OAuthServer.AppUrl(Request, OAuthServer.ResourceMetadataPath + resource.Path)}\"";
            var parameters = string.Join(", ", new[] { error, metadata }.Where(e => e != null));
            return parameters.Length == 0 ? "Bearer" : "Bearer " + parameters;
        }
    }
}
