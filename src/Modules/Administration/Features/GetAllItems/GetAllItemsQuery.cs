#if (ExampleModule)
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Application.Ports;

namespace ModularMonolith.Modules.Administration.Features.GetAllItems;

public sealed record GetAllItemsQuery : IQuery<IReadOnlyList<ItemAdminDto>>;
#endif
