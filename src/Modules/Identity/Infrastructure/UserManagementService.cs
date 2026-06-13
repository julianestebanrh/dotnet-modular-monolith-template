using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using ModularMonolith.Modules.Identity.Domain;
using ModularMonolith.Modules.Identity.Infrastructure.Persistence;
using ModularMonolith.Shared.Application.Pagination;
using ModularMonolith.Shared.Application.Ports;

namespace ModularMonolith.Modules.Identity.Infrastructure;

/// <summary>
/// Cursor-based pagination: ordered by CreatedAt DESC, Id DESC.
/// Roles fetched only for the current page — no O(n) per-user roundtrip.
/// </summary>
internal sealed class UserManagementService(
    UserManager<ApplicationUser> userManager,
    IdentityModuleDbContext dbContext) : IUserManagementService
{
    public async Task<PagedResult<UserDto>> GetAllUsersAsync(
        string? cursor, int pageSize, CancellationToken ct = default)
    {
        pageSize = Math.Clamp(pageSize, 1, 100);
        var decoded = CursorHelper.Decode(cursor);

        var q = userManager.Users.AsNoTracking();

        if (decoded.HasValue)
        {
            var (cursorCreatedAt, cursorId) = decoded.Value;
            q = q.Where(u =>
                u.CreatedAt < cursorCreatedAt ||
                (u.CreatedAt == cursorCreatedAt && u.Id < cursorId));
        }

        var users = await q
            .OrderByDescending(u => u.CreatedAt)
            .ThenByDescending(u => u.Id)
            .Take(pageSize + 1)
            .ToListAsync(ct);

        string? nextCursor = null;
        if (users.Count > pageSize)
        {
            users.RemoveAt(users.Count - 1);
            var last = users[^1];
            nextCursor = CursorHelper.Encode(last.CreatedAt, last.Id);
        }

        // Fetch roles only for this page
        var userIds = users.Select(u => u.Id).ToList();
        var userRoles = await dbContext.UserRoles
            .Where(ur => userIds.Contains(ur.UserId))
            .Join(
                dbContext.Roles,
                ur => ur.RoleId,
                r => r.Id,
                (ur, r) => new { ur.UserId, RoleName = r.Name! })
            .ToListAsync(ct);

        var rolesByUser = userRoles
            .GroupBy(ur => ur.UserId)
            .ToDictionary(g => g.Key, g => g.Select(x => x.RoleName).ToList());

        var dtos = users
            .Select(u => new UserDto(
                u.Id,
                u.Email ?? string.Empty,
                u.UserName ?? string.Empty,
                rolesByUser.GetValueOrDefault(u.Id, []),
                u.CreatedAt))
            .ToList();

        return new PagedResult<UserDto>(dtos, nextCursor);
    }
}
