using ErrorOr;
using Microsoft.EntityFrameworkCore;
using ModularMonolith.Modules.Example.Domain.ValueObjects;
using ModularMonolith.Modules.Example.Infrastructure.Persistence;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Application.Ports;
using ModularMonolith.Shared.Contracts.Events;
using ModularMonolith.Shared.Infrastructure.Outbox;

namespace ModularMonolith.Modules.Example.Features.PublishItem;

internal sealed class PublishItemCommandHandler(
    ExampleModuleDbContext dbContext,
    ICurrentUser currentUser,
    TimeProvider timeProvider) : ICommandHandler<PublishItemCommand, Success>
{
    public async Task<ErrorOr<Success>> Handle(PublishItemCommand command, CancellationToken ct)
    {
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;

        var item = await dbContext.Items
            .FirstOrDefaultAsync(i => i.Id == new ItemId(command.ItemId), ct);

        if (item is null)
            return Error.NotFound("Item.NotFound", $"Item '{command.ItemId}' was not found.");

        try
        {
            item.RequestPublication(utcNow);
        }
        catch (InvalidOperationException ex)
        {
            return Error.Validation("Item.InvalidState", ex.Message);
        }

        // Write the cross-module contract event to the outbox in the same transaction.
        // The saga handler picks this up via ProcessOutboxMessagesJob → ItemPublicationStartedSagaHandler.
        var startedEvent = new ItemPublicationStartedEvent(item.Id.Value, currentUser.UserId, currentUser.Email);
        dbContext.OutboxMessages.Add(OutboxMessage.Create(startedEvent, utcNow));

        await dbContext.SaveChangesAsync(ct);

        return Result.Success;
    }
}
