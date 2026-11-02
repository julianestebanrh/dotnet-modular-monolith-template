using System.Text.Json.Serialization;
using ModularMonolith.Shared.Application.Abstractions;

namespace ModularMonolith.Modules.Example.Features.CreateItem;

public sealed record CreateItemCommand(string Name) : ICommand<CreateItemResponse>
{
    // Set only by the authorized endpoint, never bound from the JSON payload.
    [JsonIgnore]
    public string? IdempotencyKey { get; init; }
}
