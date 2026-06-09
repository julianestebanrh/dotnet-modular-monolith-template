using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using ModularMonolith.Modules.Identity.Domain;
using ModularMonolith.Modules.Identity.Infrastructure.Persistence;
using ModularMonolith.Shared.Application.Ports;

namespace ModularMonolith.Modules.Identity.Infrastructure;

/// <summary>
/// Implements IUserManagementService using a 2-query pattern.
/// Query 1: all users via UserManager (no N+1).
/// Query 2: all UserRole+Role rows in a single JOIN, grouped in memory.
/// NEVER calls GetRolesAsync(user) per user — that would be O(n) queries.
/// </summary>
internal sealed class UserManagementService(
    UserManager<ApplicationUser> userManager,
    IdentityModuleDbContext dbContext) : IUserManagementService
{
    public async Task<IReadOnlyList<UserDto>> GetAllUsersAsync(CancellationToken ct = default)
    {
        // Query 1 — all users (no tracking needed; read-only projection)
        var users = await userManager.Users
            .AsNoTracking()
            .ToListAsync(ct);

        // Query 2 — single JOIN across UserRoles + Roles; no per-user roundtrip
        var userRoles = await dbContext.UserRoles
            .Join(
                dbContext.Roles,
                ur => ur.RoleId,
                r => r.Id,
                (ur, r) => new { ur.UserId, RoleName = r.Name! })
            .ToListAsync(ct);

        // Group role names by UserId in memory — O(n) not O(n*m)
        var rolesByUser = userRoles
            .GroupBy(ur => ur.UserId)
            .ToDictionary(g => g.Key, g => g.Select(x => x.RoleName).ToList());

        return users
            .Select(u => new UserDto(
                u.Id,
                u.Email ?? string.Empty,
                u.UserName ?? string.Empty,
                rolesByUser.GetValueOrDefault(u.Id, [])))
            .ToList();
    }
}
