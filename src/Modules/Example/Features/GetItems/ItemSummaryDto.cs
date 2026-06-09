using ModularMonolith.Modules.Example.Domain.Enums;

namespace ModularMonolith.Modules.Example.Features.GetItems;

public sealed record ItemSummaryDto(
    Guid Id,
    string Name,
    ItemStatus Status,
    DateTime CreatedAt);
