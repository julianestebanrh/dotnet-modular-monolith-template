using Microsoft.EntityFrameworkCore;
using ModularMonolith.Modules.Example.Domain.ValueObjects;
using ModularMonolith.Modules.Example.Infrastructure.Persistence;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Contracts.Events;
using ModularMonolith.Shared.Infrastructure.Inbox;
using ModularMonolith.Shared.Infrastructure.Saga;

namespace ModularMonolith.Modules.Example.Features.PublishItem;

/// <summary>
/// Handles ItemPublicationCancelledEvent — the compensation handler for the Item Publication saga.
/// Rolls the item back from PendingReview to Active and marks the saga as Failed.
///
/// Dispatched by ProcessSagaOutboxJob (the cancelled event is queued by SagaTimeoutJob
/// when the saga deadline is exceeded).
/// </summary>
#pragma warning disable CA1711
[InboxHandlerKey("example.item-publication-cancelled.handler")]
public sealed class ItemPublicationCancelledEventHandler(
    ExampleModuleDbContext dbContext,
    ISagaService sagaService,
    TimeProvider timeProvider) : IEventHandler<ItemPublicationCancelledEvent>
#pragma warning restore CA1711
{
    private const string SagaType = "example.item-publication";

    public async Task HandleAsync(ItemPublicationCancelledEvent @event, CancellationToken ct)
    {
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;

        // Bypass UserIsolation filter — this handler runs without a user context
        var item = await dbContext.Items
            .IgnoreQueryFilters(["UserIsolation"])
            .FirstOrDefaultAsync(i => i.Id == new ItemId(@event.ItemId), ct);

        if (item is null)
            return;

        item.RollbackToDraft(utcNow);
        await dbContext.SaveChangesAsync(ct);

        var saga = await sagaService.FindAsync(SagaType, @event.ItemId, ct);
        if (saga is null)
            return;

        saga.MarkFailed(utcNow);
        await sagaService.SaveAsync(saga, ct);
    }
}
