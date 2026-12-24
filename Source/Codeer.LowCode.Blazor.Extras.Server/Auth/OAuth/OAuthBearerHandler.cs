using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenIddict.Abstractions;
using OpenIddict.Validation.AspNetCore;
using System.Text.Encodings.Web;

namespace Codeer.LowCode.Blazor.Extras.Server.Auth.OAuth
{
    /// <summary>
    /// アクセストークン (Authorization: Bearer) の認証。トークンの検証は OpenIddict、その上で 宛先 (この口のためのトークンか) と
    /// セッションの印 (発行した後にパスワード変更・停止・失効が無いか) を見る。
    /// 認証できない要求には 401 と、認可サーバーの場所を書いたメタデータの URL を返す (クライアントはそこからログインへ進む)。
    /// </summary>
    internal sealed class OAuthBearerHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var result = await Context.AuthenticateAsync(OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme);
            if (!result.Succeeded || result.Principal == null) return AuthenticateResult.NoResult();

            var state = Context.RequestServices.GetRequiredService<OAuthServerState>();
            if (!result.Principal.HasAudience(state.ResourceUrl(Request))) return AuthenticateResult.Fail("The access token was not issued for this resource.");
            if (!await state.IsSessionValidAsync(Context, result.Principal)) return AuthenticateResult.Fail("The sign-in is no longer valid.");

            return AuthenticateResult.Success(new AuthenticationTicket(result.Principal, Scheme.Name));
        }

        protected override Task HandleChallengeAsync(AuthenticationProperties properties)
        {
            var state = Context.RequestServices.GetRequiredService<OAuthServerState>();
            var metadata = OAuthServer.AppUrl(Request, OAuthServer.ResourceMetadataPath + "/" + state.Settings.ResourcePath.TrimStart('/'));
            Response.StatusCode = StatusCodes.Status401Unauthorized;
            Response.Headers.WWWAuthenticate = $"Bearer resource_metadata=\"{metadata}\"";
            return Task.CompletedTask;
        }
    }
}
