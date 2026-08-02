namespace ModularMonolith.Shared.Application.Ports;

public interface IAuditLogService
{
    /// <summary>
    /// Persists an audit row.
    /// <paramref name="entityType"/> is the command/aggregate name (so the redacted
    /// dictionary keeps its provenance even though it's serialized as JSON).
    /// <paramref name="outcome"/> is <c>"success"</c> or <c>"failure"</c> — the
    /// decorator audits BOTH successful and failed command executions (REQ-AL-01).
    /// </summary>
    Task LogAsync(
        string action,
        string entityType,
        Guid userId,
        object data,
        string outcome,
        CancellationToken ct);
}
