using Microsoft.EntityFrameworkCore;
using ModularMonolith.Shared.Infrastructure.Auditing;

namespace ModularMonolith.Shared.Infrastructure.Inbox;

internal sealed class InboxService(SharedAuditDbContext dbContext) : IInboxService
{
    public Task<bool> IsProcessedAsync(Guid messageId, string handlerType, CancellationToken ct = default) =>
        dbContext.InboxMessages
            .AnyAsync(m => m.MessageId == messageId && m.HandlerType == handlerType, ct);

    public async Task MarkProcessedAsync(Guid messageId, string handlerType, DateTime processedAtUtc, CancellationToken ct = default) =>
        await dbContext.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO shared.inbox_messages (message_id, handler_type, processed_at_utc)
            VALUES ({messageId}, {handlerType}, {processedAtUtc})
            ON CONFLICT DO NOTHING
            """, ct);
}
