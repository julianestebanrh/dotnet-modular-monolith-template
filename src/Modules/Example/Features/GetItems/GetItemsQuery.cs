using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Application.Pagination;

namespace ModularMonolith.Modules.Example.Features.GetItems;

public sealed record GetItemsQuery(string? Cursor, int PageSize = 20) : IQuery<PagedResult<ItemSummaryDto>>;
