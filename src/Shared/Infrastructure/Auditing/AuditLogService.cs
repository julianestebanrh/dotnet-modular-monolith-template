using System.Text.Json;
using ModularMonolith.Shared.Application.Abstractions;

namespace ModularMonolith.Shared.Infrastructure.Auditing;

internal sealed class AuditLogService(SharedAuditDbContext dbContext) : IAuditLogService
{
    public async Task LogAsync(string action, Guid userId, object data, CancellationToken ct)
    {
        var serializedData = JsonSerializer.Serialize(data);

        var log = AuditLog.Create(
            action: action,
            entityType: data.GetType().Name,
            entityId: userId.ToString(),
            userId: userId == Guid.Empty ? null : userId.ToString(),
            data: serializedData);

        dbContext.AuditLogs.Add(log);
        await dbContext.SaveChangesAsync(ct);
    }
}
