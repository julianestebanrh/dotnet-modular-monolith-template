#if (ExampleModule)
using ErrorOr;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Application.Pagination;
using ModularMonolith.Shared.Application.Ports;

namespace ModularMonolith.Modules.Administration.Features.GetAllItems;

internal sealed class GetAllItemsQueryHandler(
    IItemAdminService itemAdminService)
    : IQueryHandler<GetAllItemsQuery, PagedResult<ItemAdminDto>>
{
    public async Task<ErrorOr<PagedResult<ItemAdminDto>>> Handle(
        GetAllItemsQuery query, CancellationToken ct)
    {
        var result = await itemAdminService.GetAllItemsAsync(query.Cursor, query.PageSize, ct);
        return ErrorOrFactory.From(result);
    }
}
#endif
