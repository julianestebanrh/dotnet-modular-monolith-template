using System.Text.Json;
using ErrorOr;
using ModularMonolith.Shared.Application.Idempotency;
using ModularMonolith.Shared.Infrastructure.Idempotency;
using ModularMonolith.Modules.Example.Domain;
using ModularMonolith.Modules.Example.Infrastructure.Persistence;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Application.Ports;
using ModularMonolith.Shared.Contracts.Events;
using ModularMonolith.Shared.Infrastructure.Outbox;

namespace ModularMonolith.Modules.Example.Features.CreateItem;

internal sealed class CreateItemCommandHandler(
    ExampleModuleDbContext dbContext,
    ICurrentUser currentUser,
    TimeProvider timeProvider) : ICommandHandler<CreateItemCommand, CreateItemResponse>
{
    internal const string Operation = "example.items.create.v1";
    private static readonly JsonSerializerOptions ResponseJson = new(JsonSerializerDefaults.Web);

    public async Task<ErrorOr<CreateItemResponse>> Handle(CreateItemCommand command, CancellationToken ct)
    {
        if (command.IdempotencyKey is null)
            return await CreateAsync(command, ct);

        var stored = await PostgresIdempotency.ExecuteAsync(dbContext, currentUser.UserId, Operation,
            command.IdempotencyKey, PostgresIdempotency.Fingerprint(new { command.Name }), async token =>
            {
                var response = await CreateAsync(command, token);
                return new IdempotencyResponse(201, JsonSerializer.Serialize(response, ResponseJson),
                    "application/json; charset=utf-8", $"/api/v1/items/{response.ItemId}");
            }, timeProvider, ct);
        if (stored.IsError) return stored.Errors;
        var body = JsonSerializer.Deserialize<CreateItemResponse>(stored.Value.Body, ResponseJson)!;
        return body with { StoredResponse = stored.Value };
    }

    private async Task<CreateItemResponse> CreateAsync(CreateItemCommand command, CancellationToken ct)
    {
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        var item = Item.Create(command.Name, currentUser.UserId);

        dbContext.Items.Add(item);

        // Also write the cross-module contract event to the Outbox in the same transaction.
        // The ConvertDomainEventsToOutboxMessagesInterceptor handles the internal ItemCreatedDomainEvent.
        // We manually add ExampleItemCreatedEvent because it is a cross-module contract, not a domain event.
        var crossModuleEvent = new ExampleItemCreatedEvent(item.Id.Value, item.Name, item.UserId);
        dbContext.Enqueue(crossModuleEvent, utcNow);

        await dbContext.SaveChangesAsync(ct);

        return new CreateItemResponse(item.Id.Value);
    }
}
