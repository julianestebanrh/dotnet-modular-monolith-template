namespace ModularMonolith.Shared.Domain;

/// <summary>
/// Marker interface for domain events. Use DomainEvent as the base record.
/// </summary>
public interface IDomainEvent;

public abstract record DomainEvent : IDomainEvent
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public DateTime OccurredOnUtc { get; init; } = DateTime.UtcNow;
}
