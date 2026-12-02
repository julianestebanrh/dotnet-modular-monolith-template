using ModularMonolith.Modules.Identity.Domain;

namespace ModularMonolith.Modules.Identity.Infrastructure.Auth;

internal interface IPermissionService
{
    Task<IReadOnlyList<string>> GetPermissionsAsync(ApplicationUser user);
}
