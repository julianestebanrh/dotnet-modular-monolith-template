#if (ExampleModule)
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Application.Pagination;
using ModularMonolith.Shared.Application.Ports;

namespace ModularMonolith.Modules.Administration.Features.GetAllItems;

public sealed record GetAllItemsQuery(string? Cursor, int PageSize = 20) : IQuery<PagedResult<ItemAdminDto>>;
#endif
