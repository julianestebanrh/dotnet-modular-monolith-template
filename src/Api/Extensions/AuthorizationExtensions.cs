namespace ModularMonolith.Api.Extensions;

internal static class AuthorizationExtensions
{
    /// <summary>
    /// Ensures authorization is registered at the host level.
    /// PermissionAuthorizationPolicyProvider is registered by IdentityModule;
    /// this call ensures AddAuthorization() is present even without the Identity module.
    /// </summary>
    public static IServiceCollection AddAuthorizationWithPermissions(this IServiceCollection services)
    {
        // IdentityModule already registers PermissionAuthorizationPolicyProvider as Singleton
        // and calls AddAuthorization(). This call is a host-level safety net.
        services.AddAuthorization();
        return services;
    }
}
