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
    ICurrentUser currentUser,
    TimeProvider timeProvider) : ICommandHandler<CreateItemCommand, CreateItemResponse>
{
    public async Task<ErrorOr<CreateItemResponse>> Handle(CreateItemCommand command, CancellationToken ct)
    {
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        var item = Item.Create(command.Name, currentUser.UserId);

        dbContext.Items.Add(item);

        // Also write the cross-module contract event to the Outbox in the same transaction.
        // The ConvertDomainEventsToOutboxMessagesInterceptor handles the internal ItemCreatedDomainEvent.
        // We manually add ExampleItemCreatedEvent because it is a cross-module contract, not a domain event.
        var crossModuleEvent = new ExampleItemCreatedEvent(item.Id.Value, item.Name, item.UserId);
        dbContext.OutboxMessages.Add(OutboxMessage.Create(crossModuleEvent, utcNow));

        await dbContext.SaveChangesAsync(ct);

        return new CreateItemResponse(item.Id.Value);
    }
}
