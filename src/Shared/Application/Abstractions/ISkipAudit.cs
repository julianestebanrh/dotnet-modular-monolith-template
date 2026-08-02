namespace ModularMonolith.Shared.Application.Abstractions;

/// <summary>
/// Marker interface. Commands implementing this opt OUT of audit logging.
/// The default behavior of the audit decorator is to log EVERY command; only
/// commands explicitly carrying this interface (e.g. fire-and-forget or
/// high-frequency internal commands) suppress the audit row.
/// </summary>
public interface ISkipAudit;
