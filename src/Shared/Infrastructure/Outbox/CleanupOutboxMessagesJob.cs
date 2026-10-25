using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ModularMonolith.Shared.Infrastructure.Outbox;

/// <summary>
/// Hangfire weekly job. Deletes processed outbox messages older than 7 days across ALL contexts.
///
/// CRITICAL: resolves contexts via GetServices&lt;IOutboxContext&gt;() — NOT GetServices&lt;BaseModuleDbContext&gt;().
/// Identity rows (in IdentityModuleDbContext) are included.
/// See CLAUDE.md Section 1.
/// </summary>
public sealed partial class CleanupOutboxMessagesJob(
    IServiceScopeFactory scopeFactory,
    ILogger<CleanupOutboxMessagesJob> logger,
    TimeProvider timeProvider)
{
    private static readonly TimeSpan RetentionPeriod = TimeSpan.FromDays(7);

    public async Task Execute()
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var contexts = scope.ServiceProvider.GetServices<IOutboxContext>();

        foreach (var db in contexts)
        {
            var cutoff = timeProvider.GetUtcNow().UtcDateTime - RetentionPeriod;
            var deleted = await db.OutboxMessages
                .Where(m => m.ProcessedOnUtc != null && m.ProcessedOnUtc < cutoff)
                .ExecuteDeleteAsync();

            if (deleted > 0)
                LogDeleted(logger, deleted, RetentionPeriod.Days);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Deleted {Count} processed outbox messages older than {Days} days")]
    private static partial void LogDeleted(ILogger logger, int count, int days);
}
