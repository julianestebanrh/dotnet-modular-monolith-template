using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Contracts.Events;
using ModularMonolith.Shared.Infrastructure.Inbox;
using ModularMonolith.Shared.Infrastructure.Saga;

namespace ModularMonolith.Modules.Example.Features.PublishItem;

/// <summary>
/// Handles ItemPublicationEmailSentEvent — the second step of the Item Publication saga.
/// Advances the saga to "Publishing" and queues PublishItemRequestedEvent to the saga outbox
/// so ProcessSagaOutboxJob dispatches it back to the Example module's publish handler.
///
/// Dispatched by ProcessOutboxMessagesJob (the EmailSent event comes from the Notifications module outbox).
/// </summary>
#pragma warning disable CA1711
[InboxHandlerKey("example.item-publication-email-sent.saga")]
public sealed class ItemPublicationEmailSentSagaHandler(
    ISagaService sagaService,
    TimeProvider timeProvider) : ISagaHandler<ItemPublicationEmailSentEvent>
#pragma warning restore CA1711
{
    private const string SagaType = "example.item-publication";

    public async Task HandleAsync(ItemPublicationEmailSentEvent @event, CancellationToken ct)
    {
        var saga = await sagaService.FindAsync(SagaType, @event.ItemId, ct);
        if (saga is null)
            return; // Late or duplicate — saga already completed or not found

        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        saga.AdvanceTo("Publishing", saga.Data, utcNow);

        await sagaService.SaveAsync(saga, new PublishItemRequestedEvent(@event.ItemId), ct);
    }
}
