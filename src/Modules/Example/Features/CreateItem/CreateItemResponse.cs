using System.Text.Json.Serialization;
using ModularMonolith.Shared.Application.Idempotency;

namespace ModularMonolith.Modules.Example.Features.CreateItem;

public sealed record CreateItemResponse(Guid ItemId)
{
    [JsonIgnore]
    public IdempotencyResponse? StoredResponse { get; init; }
}
