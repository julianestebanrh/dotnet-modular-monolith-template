namespace ModularMonolith.Shared.Infrastructure.Saga;

/// <summary>
/// Provides transactional saga state management.
/// SaveAsync variants commit the SagaInstance update AND a SagaOutboxMessage in a single
/// SagaModuleDbContext.SaveChangesAsync call — guaranteeing atomic state + event emission (SC-06).
/// </summary>
public interface ISagaService
{
    /// <summary>Finds an existing saga instance by type and correlation ID. Returns null if not found.</summary>
    Task<SagaInstance?> FindAsync(string sagaType, Guid correlationId, CancellationToken ct = default);

    /// <summary>
    /// Loads an existing saga or creates a new one if none exists.
    /// The new instance is tracked but NOT yet saved — caller must call SaveAsync.
    /// </summary>
    Task<SagaInstance> GetOrCreateAsync(
        string sagaType,
        Guid correlationId,
        string firstStep,
        string data,
        DateTime deadlineUtc,
        DateTime utcNow,
        CancellationToken ct = default);

    /// <summary>
    /// Persists the updated SagaInstance AND queues the next event in a single transaction.
    /// Use for non-terminal steps (Running → next step, or Running → Compensating with a compensation event).
    /// </summary>
    Task SaveAsync<TEvent>(SagaInstance saga, TEvent nextEvent, CancellationToken ct = default)
        where TEvent : notnull;

    /// <summary>
    /// Persists the updated SagaInstance with no outbox message.
    /// Use for terminal states (Completed or Failed — no further events queued).
    /// </summary>
    Task SaveAsync(SagaInstance saga, CancellationToken ct = default);
}
