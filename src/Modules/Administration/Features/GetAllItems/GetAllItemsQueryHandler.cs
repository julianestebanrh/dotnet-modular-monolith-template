#if (ExampleModule)
using ErrorOr;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Application.Ports;

namespace ModularMonolith.Modules.Administration.Features.GetAllItems;

internal sealed class GetAllItemsQueryHandler(
    IItemAdminService itemAdminService)
    : IQueryHandler<GetAllItemsQuery, IReadOnlyList<ItemAdminDto>>
{
    public async Task<ErrorOr<IReadOnlyList<ItemAdminDto>>> Handle(
        GetAllItemsQuery query, CancellationToken ct)
    {
        var items = await itemAdminService.GetAllItemsAsync(ct);
        return ErrorOrFactory.From(items);
    }
}
#endif
