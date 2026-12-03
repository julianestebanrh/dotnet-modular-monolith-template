using System.Text.Json;
using ModularMonolith.Shared.Application.Ports;

namespace ModularMonolith.Shared.Infrastructure.Auditing;

internal sealed class AuditLogService(SharedAuditDbContext dbContext, TimeProvider timeProvider) : IAuditLogService
{
    public async Task LogAsync(
        string action,
        string entityType,
        Guid userId,
        object data,
        string outcome,
        CancellationToken ct)
    {
        var serializedData = JsonSerializer.Serialize(data);

        var log = AuditLog.Create(
            action: action,
            entityType: entityType,
            entityId: userId.ToString(),
            userId: userId == Guid.Empty ? null : userId.ToString(),
            data: serializedData,
            utcNow: timeProvider.GetUtcNow().UtcDateTime,
            outcome: outcome);

        dbContext.AuditLogs.Add(log);
        await dbContext.SaveChangesAsync(ct);
    }
}
