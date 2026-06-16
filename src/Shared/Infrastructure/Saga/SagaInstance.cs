namespace ModularMonolith.Shared.Infrastructure.Saga;

public enum SagaStatus
{
    Running,
    Completed,
    Compensating,
    Failed
}

/// <summary>
/// Infrastructure entity (NOT a domain aggregate) that tracks saga state.
/// Stored in schema "saga", table "saga_instances".
/// xmin system column used for optimistic concurrency — mapped via UseXminAsConcurrencyToken().
/// All mutators take DateTime utcNow — never calls DateTime.UtcNow directly (TimeProvider rule).
/// </summary>
public sealed class SagaInstance
{
    private SagaInstance() { } // For EF Core

    public Guid Id { get; private set; }
    public string SagaType { get; private set; } = string.Empty;
    public Guid CorrelationId { get; private set; }
    public string CurrentStep { get; private set; } = string.Empty;
    public SagaStatus Status { get; private set; }
    public string Data { get; private set; } = "{}";
    public DateTime DeadlineUtc { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }
    public string? Error { get; private set; }

    /// <summary>
    /// Maps to PostgreSQL xmin system column via UseXminAsConcurrencyToken().
    /// Provides optimistic concurrency without an explicit rowversion column.
    /// </summary>
    public uint Version { get; private set; }

    public static SagaInstance Create(
        string sagaType,
        Guid correlationId,
        string initialStep,
        string data,
        DateTime deadlineUtc,
        DateTime utcNow)
    {
        return new SagaInstance
        {
            Id = Guid.NewGuid(),
            SagaType = sagaType,
            CorrelationId = correlationId,
            CurrentStep = initialStep,
            Status = SagaStatus.Running,
            Data = data,
            DeadlineUtc = deadlineUtc,
            CreatedAtUtc = utcNow,
            UpdatedAtUtc = utcNow
        };
    }

    /// <summary>Advances the saga to the next step. Only valid from Running status.</summary>
    public void AdvanceTo(string step, string data, DateTime utcNow)
    {
        if (Status != SagaStatus.Running)
            throw new InvalidOperationException(
                $"Cannot advance saga '{SagaType}' from status '{Status}'. Only Running sagas can be advanced.");

        CurrentStep = step;
        Data = data;
        UpdatedAtUtc = utcNow;
    }

    /// <summary>Completes the saga. Only valid from Running status.</summary>
    public void Complete(DateTime utcNow)
    {
        if (Status != SagaStatus.Running)
            throw new InvalidOperationException(
                $"Cannot complete saga '{SagaType}' from status '{Status}'. Only Running sagas can be completed.");

        Status = SagaStatus.Completed;
        UpdatedAtUtc = utcNow;
    }

    /// <summary>
    /// Transitions to Compensating. Only valid from Running status.
    /// Called by SagaTimeoutJob or when the saga detects an unrecoverable failure.
    /// </summary>
    public void StartCompensation(string reason, DateTime utcNow)
    {
        if (Status != SagaStatus.Running)
            throw new InvalidOperationException(
                $"Cannot start compensation for saga '{SagaType}' from status '{Status}'. Only Running sagas can be compensated.");

        Status = SagaStatus.Compensating;
        Error = reason;
        UpdatedAtUtc = utcNow;
    }

    /// <summary>Marks the saga as failed after compensation. Only valid from Compensating status.</summary>
    public void MarkFailed(DateTime utcNow)
    {
        if (Status != SagaStatus.Compensating)
            throw new InvalidOperationException(
                $"Cannot mark saga '{SagaType}' as failed from status '{Status}'. Only Compensating sagas can be marked failed.");

        Status = SagaStatus.Failed;
        UpdatedAtUtc = utcNow;
    }
}
