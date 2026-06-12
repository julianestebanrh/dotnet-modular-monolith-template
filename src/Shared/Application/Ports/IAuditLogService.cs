namespace ModularMonolith.Shared.Application.Ports;

public interface IAuditLogService
{
    Task LogAsync(string action, Guid userId, object data, CancellationToken ct);
}
