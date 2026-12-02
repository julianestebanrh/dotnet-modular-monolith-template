using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModularMonolith.Shared.Infrastructure.Auditing;

namespace ModularMonolith.Shared.Infrastructure.Inbox;

/// <summary>
/// Hangfire weekly job. Deletes Inbox markers older than 30 days.
///
/// A marker only matters while its Outbox message can still be redelivered, which ends when that message is
/// processed or dead-lettered. <see cref="Outbox.CleanupOutboxMessagesJob"/> keeps processed rows for seven days
/// and never redelivers them, so a 30-day retention leaves a wide margin and stops the table growing without bound.
/// </summary>
public sealed partial class CleanupInboxMessagesJob(
    IServiceScopeFactory scopeFactory,
    ILogger<CleanupInboxMessagesJob> logger,
    TimeProvider timeProvider)
{
    private static readonly TimeSpan RetentionPeriod = TimeSpan.FromDays(30);

    public async Task Execute()
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SharedAuditDbContext>();

        var cutoff = timeProvider.GetUtcNow().UtcDateTime - RetentionPeriod;
        var deleted = await db.InboxMessages
            .Where(m => m.ProcessedAtUtc < cutoff)
            .ExecuteDeleteAsync();

        if (deleted > 0)
            LogDeleted(logger, deleted, RetentionPeriod.Days);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Deleted {Count} inbox markers older than {Days} days")]
    private static partial void LogDeleted(ILogger logger, int count, int days);
}
