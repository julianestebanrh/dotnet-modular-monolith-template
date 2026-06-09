namespace ModularMonolith.Shared.Application.Abstractions;

public interface IAuditLogService
{
    Task LogAsync(string action, Guid userId, object data, CancellationToken ct);
}
