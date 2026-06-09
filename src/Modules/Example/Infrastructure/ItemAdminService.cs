using Microsoft.EntityFrameworkCore;
using ModularMonolith.Modules.Example.Infrastructure.Persistence;
using ModularMonolith.Shared.Application.Ports;

namespace ModularMonolith.Modules.Example.Infrastructure;

/// <summary>
/// Implements IItemAdminService: returns ALL items across ALL users.
///
/// Key design: IgnoreQueryFilters(["UserIsolation"]) bypasses ONLY the per-user isolation filter
/// so the admin sees every user's items. The SoftDelete filter is left active by default;
/// however, named IgnoreQueryFilters disables ALL named filters, so deleted items are
/// excluded manually with .Where(i => i.DeletedAt == null).
///
/// ADR-8: This class MUST NOT be injected into the Administration module.
/// The Administration module only knows IItemAdminService from Shared.Application.Ports.
/// </summary>
internal sealed class ItemAdminService(ExampleModuleDbContext dbContext) : IItemAdminService
{
    public async Task<IReadOnlyList<ItemAdminDto>> GetAllItemsAsync(CancellationToken ct = default)
    {
        return await dbContext.Items
            // Bypass the named "UserIsolation" filter — admin reads across ALL users.
            // This also disables "SoftDelete", so we enforce it manually in the WHERE clause.
            .IgnoreQueryFilters(["UserIsolation"])
            .AsNoTracking()
            .Where(i => i.DeletedAt == null)         // SoftDelete enforced manually
            .OrderByDescending(i => i.CreatedAt)
            .Select(i => new ItemAdminDto(
                i.Id.Value,
                i.Name,
                i.UserId,
                i.Status.ToString(),
                i.CreatedAt))
            .ToListAsync(ct);
    }
}
