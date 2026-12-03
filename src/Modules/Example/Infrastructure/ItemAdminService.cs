using Microsoft.EntityFrameworkCore;
using ModularMonolith.Modules.Example.Domain.ValueObjects;
using ModularMonolith.Modules.Example.Infrastructure.Persistence;
using ModularMonolith.Shared.Application.Pagination;
using ModularMonolith.Shared.Application.Ports;

namespace ModularMonolith.Modules.Example.Infrastructure;

/// <summary>
/// Cursor-based pagination across ALL users' items (admin view).
/// IgnoreQueryFilters(["UserIsolation"]) bypasses per-user isolation only.
/// SoftDelete filter is disabled by IgnoreQueryFilters, so enforced manually via Where.
/// ADR-8: never inject into Administration module — only via IItemAdminService port.
/// </summary>
internal sealed class ItemAdminService(ExampleModuleDbContext dbContext) : IItemAdminService
{
    public async Task<PagedResult<ItemAdminDto>> GetAllItemsAsync(
        string? cursor, int pageSize, CancellationToken ct = default)
    {
        pageSize = Math.Clamp(pageSize, 1, 100);
        var decoded = CursorHelper.Decode(cursor);

        var q = dbContext.Items
            .IgnoreQueryFilters(["UserIsolation"])
            .AsNoTracking()
            .Where(i => i.DeletedAt == null);

        if (decoded.HasValue)
        {
            var (cursorCreatedAt, cursorId) = decoded.Value;
            var cursorItemId = ItemId.From(cursorId);
            q = q.Where(i =>
                i.CreatedAt < cursorCreatedAt ||
                (i.CreatedAt == cursorCreatedAt && i.Id < cursorItemId));
        }

        var items = await q
            .OrderByDescending(i => i.CreatedAt)
            .ThenByDescending(i => EF.Property<Guid>(i, "Id"))
            .Take(pageSize + 1)
            .Select(i => new ItemAdminDto(i.Id.Value, i.Name, i.UserId, i.Status.ToString(), i.CreatedAt))
            .ToListAsync(ct);

        string? nextCursor = null;
        if (items.Count > pageSize)
        {
            items.RemoveAt(items.Count - 1);
            var last = items[^1];
            nextCursor = CursorHelper.Encode(last.CreatedAt, last.Id);
        }

        return new PagedResult<ItemAdminDto>(items, nextCursor);
    }
}
