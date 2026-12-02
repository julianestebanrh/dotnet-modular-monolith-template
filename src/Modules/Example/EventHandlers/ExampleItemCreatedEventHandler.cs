using Microsoft.Extensions.Logging;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Contracts.Events;
using ModularMonolith.Shared.Infrastructure.Inbox;

namespace ModularMonolith.Modules.Example.EventHandlers;

/// <summary>
/// Demo event handler showing how the Example module can consume its own cross-module contract event.
/// In a real system, another module would handle ExampleItemCreatedEvent (e.g. Analytics).
/// This handler demonstrates the full Outbox loop:
///   Create item → domain event → interceptor → Outbox → ProcessOutboxMessagesJob → this handler.
/// </summary>
#pragma warning disable CA1711 // IEventHandler intentionally ends in EventHandler
[InboxHandlerKey("example.item-created.handler")]
public sealed partial class ExampleItemCreatedEventHandler(
    ILogger<ExampleItemCreatedEventHandler> logger) : IEventHandler<ExampleItemCreatedEvent>
#pragma warning restore CA1711
{
    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Item {ItemId} was created by user {UserId} — cross-module notification received")]
    private static partial void LogItemCreated(ILogger logger, Guid itemId, Guid userId);

    public Task HandleAsync(ExampleItemCreatedEvent domainEvent, CancellationToken ct)
    {
        LogItemCreated(logger, domainEvent.ItemId, domainEvent.UserId);
        return Task.CompletedTask;
    }
}
