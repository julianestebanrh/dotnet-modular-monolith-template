using Microsoft.AspNetCore.Identity;
using ModularMonolith.Modules.Identity.Domain;

namespace ModularMonolith.Modules.Identity.Infrastructure.Auth;

internal sealed class PermissionService(
    UserManager<ApplicationUser> userManager,
    RoleManager<IdentityRole<Guid>> roleManager) : IPermissionService
{
    public async Task<IReadOnlyList<string>> GetPermissionsAsync(ApplicationUser user)
    {
        var permissions = new HashSet<string>();

        var roleNames = await userManager.GetRolesAsync(user);
        foreach (var roleName in roleNames)
        {
            var role = await roleManager.FindByNameAsync(roleName);
            if (role is null) continue;

            var roleClaims = await roleManager.GetClaimsAsync(role);
            foreach (var c in roleClaims.Where(c => c.Type == "permissions"))
                permissions.Add(c.Value);
        }

        return [.. permissions];
    }
}
