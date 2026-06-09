using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;

namespace ModularMonolith.Modules.Identity.Infrastructure.Auth;

/// <summary>
/// Dynamically creates an authorization policy for any permission claim value.
/// Usage: .RequireAuthorization("items:manage") — policy is created on demand.
/// </summary>
public sealed class PermissionAuthorizationPolicyProvider(IOptions<AuthorizationOptions> options)
    : DefaultAuthorizationPolicyProvider(options)
{
    public override async Task<AuthorizationPolicy?> GetPolicyAsync(string policyName)
    {
        // First check if there is already a registered policy with that name
        var existingPolicy = await base.GetPolicyAsync(policyName);
        if (existingPolicy is not null)
            return existingPolicy;

        // Otherwise create a permission policy dynamically
        return new AuthorizationPolicyBuilder()
            .RequireAuthenticatedUser()
            .RequireClaim("permissions", policyName)
            .Build();
    }
}
