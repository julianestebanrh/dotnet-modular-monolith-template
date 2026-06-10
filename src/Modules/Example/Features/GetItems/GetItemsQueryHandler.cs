using ErrorOr;
using Mapster;
using Microsoft.EntityFrameworkCore;
using Microsoft.FeatureManagement;
using ModularMonolith.Modules.Example.Domain;
using ModularMonolith.Modules.Example.Domain.ValueObjects;
using ModularMonolith.Modules.Example.Infrastructure.Persistence;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Application.Constants;
using ModularMonolith.Shared.Application.Pagination;

namespace ModularMonolith.Modules.Example.Features.GetItems;

internal sealed class GetItemsQueryHandler(
    ExampleModuleDbContext dbContext,
    IFeatureManager featureManager) : IQueryHandler<GetItemsQuery, PagedResult<ItemSummaryDto>>
{
    public async Task<ErrorOr<PagedResult<ItemSummaryDto>>> Handle(GetItemsQuery query, CancellationToken ct)
    {
        var pageSize = Math.Clamp(query.PageSize, 1, 100);
        var decoded = CursorHelper.Decode(query.Cursor);

        var isExampleFeatureEnabled = await featureManager.IsEnabledAsync(FeatureFlags.ExampleFeature);

        IQueryable<Item> q = dbContext.Items.AsNoTracking();

        if (decoded.HasValue)
        {
            var cursorCreatedAt = decoded.Value.CreatedAt;
            var cursorItemId = ItemId.From(decoded.Value.Id);

            q = q.Where(i =>
                i.CreatedAt < cursorCreatedAt ||
                (i.CreatedAt == cursorCreatedAt && i.Id < cursorItemId));
        }

        // FeatureFlags.ExampleFeature gates the sort strategy:
        //   OFF (default) — newest first (CreatedAt DESC), ideal for activity feeds
        //   ON            — alphabetical (Name ASC), useful for a "browse" view
        // This is the canonical pattern for a flag-gated behavioral branch.
        q = isExampleFeatureEnabled
            ? q.OrderBy(i => i.Name).ThenBy(i => EF.Property<Guid>(i, "Id"))
            : q.OrderByDescending(i => i.CreatedAt).ThenByDescending(i => EF.Property<Guid>(i, "Id"));

        var items = await q
            .Take(pageSize + 1)
            .ProjectToType<ItemSummaryDto>()
            .ToListAsync(ct);

        string? nextCursor = null;
        if (items.Count > pageSize)
        {
            items.RemoveAt(items.Count - 1);
            var last = items[^1];
            nextCursor = CursorHelper.Encode(last.CreatedAt, last.Id);
        }

        return new PagedResult<ItemSummaryDto>(items, nextCursor);
    }
}
