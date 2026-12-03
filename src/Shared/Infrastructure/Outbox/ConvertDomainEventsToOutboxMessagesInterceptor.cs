using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Options;
using ModularMonolith.Shared.Domain;

namespace ModularMonolith.Shared.Infrastructure.Outbox;

public sealed class ConvertDomainEventsToOutboxMessagesInterceptor(
    OutboxPayloadProtector protector,
    IOptions<OutboxOptions> options,
    TimeProvider timeProvider) : SaveChangesInterceptor
{
    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        if (eventData.Context is null)
            return await base.SavingChangesAsync(eventData, result, cancellationToken);

        var domainEvents = eventData.Context.ChangeTracker
            .Entries<IHasDomainEvents>()
            .SelectMany(e => e.Entity.DomainEvents)
            .ToList();

        var utcNow = timeProvider.GetUtcNow().UtcDateTime;

        var outboxMessages = domainEvents
            .Select(domainEvent => new OutboxMessage
            {
                Id = Guid.NewGuid(),
                Type = domainEvent.GetType().GetCustomAttribute<EventTypeNameAttribute>()?.Name
                    ?? domainEvent.GetType().AssemblyQualifiedName
                    ?? domainEvent.GetType().FullName!,
                Content = JsonSerializer.Serialize(domainEvent, domainEvent.GetType()),
                OccurredOnUtc = utcNow
            })
            .ToList();

        if (outboxMessages.Count > 0)
            await eventData.Context.Set<OutboxMessage>().AddRangeAsync(outboxMessages, cancellationToken);

        // Every new row (converted domain events and explicitly enqueued Contract events) remembers the trace that
        // produced it, so the processor can continue it. A W3C id is required: hierarchical ids cannot be parsed back.
        var traceParent = Activity.Current is { IdFormat: ActivityIdFormat.W3C } current ? current.Id : null;
        if (traceParent is not null)
        {
            foreach (var entry in eventData.Context.ChangeTracker.Entries<OutboxMessage>()
                         .Where(entry => entry.State == EntityState.Added && entry.Entity.TraceParent is null))
                entry.Entity.TraceParent = traceParent;
        }

        // Include explicitly enqueued Contract events as well as the domain events just converted.
        // Protect is idempotent, so a save retry never wraps an already encrypted field again.
        if (options.Value.EncryptSensitiveFields)
        {
            foreach (var entry in eventData.Context.ChangeTracker.Entries<OutboxMessage>()
                         .Where(entry => entry.State == EntityState.Added))
                entry.Property(nameof(OutboxMessage.Content)).CurrentValue =
                    protector.Protect(entry.Entity.Type, entry.Entity.Content);
        }

        // Clear domain events AFTER converting — entity state remains clean for the save
        foreach (var entry in eventData.Context.ChangeTracker.Entries<IHasDomainEvents>())
            entry.Entity.ClearDomainEvents();

        return await base.SavingChangesAsync(eventData, result, cancellationToken);
    }
}
