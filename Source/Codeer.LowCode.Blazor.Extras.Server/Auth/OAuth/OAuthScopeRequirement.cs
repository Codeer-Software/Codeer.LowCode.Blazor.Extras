using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Codeer.LowCode.Blazor.Extras.Server.Auth.OAuth
{
    /// <summary>アクセストークンに (その口で効く) スコープがあること。</summary>
    internal sealed class OAuthScopeRequirement(string scope) : AuthorizationHandler<OAuthScopeRequirement>, IAuthorizationRequirement
    {
        public string Scope { get; } = scope;

        protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, OAuthScopeRequirement requirement)
        {
            if (OAuthServer.HasScope(context.User, requirement.Scope)) context.Succeed(requirement);
            return Task.CompletedTask;
        }

        /// <summary>要求の口に付いた認可ポリシーが求めるスコープ。</summary>
        public static async Task<IReadOnlyList<string>> GetRequiredScopesAsync(HttpContext http)
        {
            var metadata = http.GetEndpoint()?.Metadata;
            if (metadata == null) return [];
            var policies = metadata.GetOrderedMetadata<AuthorizationPolicy>().ToList();
            var provider = http.RequestServices.GetRequiredService<IAuthorizationPolicyProvider>();
            foreach (var data in metadata.GetOrderedMetadata<IAuthorizeData>())
            {
                if (!string.IsNullOrEmpty(data.Policy) && await provider.GetPolicyAsync(data.Policy) is { } policy) policies.Add(policy);
            }
            return policies.SelectMany(p => p.Requirements).OfType<OAuthScopeRequirement>().Select(r => r.Scope).Distinct(StringComparer.Ordinal).ToList();
        }
    }
}
