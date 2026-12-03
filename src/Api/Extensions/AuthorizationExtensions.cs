using Microsoft.AspNetCore.Authorization;

namespace ModularMonolith.Api.Extensions;

internal static class AuthorizationExtensions
{
    /// <summary>
    /// Registers authorization with a deny-by-default fallback policy: any endpoint (or middleware-handled path such
    /// as the Hangfire dashboard or an unmatched route) that declares neither an authorization requirement nor
    /// <c>AllowAnonymous</c> requires an authenticated user. Forgetting <c>RequireAuthorization</c> on a new endpoint
    /// therefore fails closed. Public endpoints must opt out explicitly with <c>AllowAnonymous()</c>, and
    /// <c>DenyByDefaultAuthorizationTests</c> pins the complete anonymous surface.
    /// PermissionAuthorizationPolicyProvider (registered by IdentityModule) inherits the fallback through
    /// DefaultAuthorizationPolicyProvider.
    /// </summary>
    public static IServiceCollection AddAuthorizationWithPermissions(this IServiceCollection services)
    {
        services.AddAuthorization(options => options.FallbackPolicy = DenyByDefaultPolicy);
        return services;
    }

    internal static AuthorizationPolicy DenyByDefaultPolicy { get; } =
        new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();
}
