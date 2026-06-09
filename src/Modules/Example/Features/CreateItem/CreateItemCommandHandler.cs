using System.Text.Json;
using ErrorOr;
using ModularMonolith.Modules.Example.Domain;
using ModularMonolith.Modules.Example.Infrastructure.Persistence;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Application.Ports;
using ModularMonolith.Shared.Contracts.Events;
using ModularMonolith.Shared.Infrastructure.Outbox;

namespace ModularMonolith.Modules.Example.Features.CreateItem;

internal sealed class CreateItemCommandHandler(
    ExampleModuleDbContext dbContext,
    ICurrentUser currentUser) : ICommandHandler<CreateItemCommand, CreateItemResponse>
{
    public async Task<ErrorOr<CreateItemResponse>> Handle(CreateItemCommand command, CancellationToken ct)
    {
        var item = Item.Create(command.Name, currentUser.UserId);

        dbContext.Items.Add(item);

        // Also write the cross-module contract event to the Outbox in the same transaction.
        // The ConvertDomainEventsToOutboxMessagesInterceptor handles the internal ItemCreatedDomainEvent.
        // We manually add ExampleItemCreatedEvent because it is a cross-module contract, not a domain event.
        var crossModuleEvent = new ExampleItemCreatedEvent(item.Id.Value, item.Name, item.UserId);
        dbContext.OutboxMessages.Add(new OutboxMessage
        {
            Id = Guid.NewGuid(),
            Type = typeof(ExampleItemCreatedEvent).AssemblyQualifiedName ?? typeof(ExampleItemCreatedEvent).Name,
            Content = JsonSerializer.Serialize(crossModuleEvent),
            OccurredOnUtc = DateTime.UtcNow
        });

        await dbContext.SaveChangesAsync(ct);

        return new CreateItemResponse(item.Id.Value);
    }
}
