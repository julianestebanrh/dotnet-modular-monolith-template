using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ModularMonolith.Shared.Infrastructure.Outbox;

/// <summary>
/// Hangfire weekly job. Deletes delivered outbox messages older than 7 days across ALL contexts. Dead-lettered
/// messages are kept for <see cref="OutboxOptions.DeadLetterRetentionDays"/> so operators can inspect and replay them.
///
/// CRITICAL: resolves contexts via GetServices&lt;IOutboxContext&gt;() — NOT GetServices&lt;BaseModuleDbContext&gt;().
/// Identity rows (in IdentityModuleDbContext) are included.
/// See CLAUDE.md Section 1.
/// </summary>
public sealed partial class CleanupOutboxMessagesJob(
    IServiceScopeFactory scopeFactory,
    ILogger<CleanupOutboxMessagesJob> logger,
    TimeProvider timeProvider,
    IOptions<OutboxOptions>? options = null)
{
    private readonly OutboxOptions _options = options?.Value ?? new OutboxOptions();

    private static readonly TimeSpan RetentionPeriod = TimeSpan.FromDays(7);

    public async Task Execute()
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var contexts = scope.ServiceProvider.GetServices<IOutboxContext>();

        foreach (var db in contexts)
        {
            var now = timeProvider.GetUtcNow().UtcDateTime;
            var cutoff = now - RetentionPeriod;
            var deleted = await db.OutboxMessages
                .Where(m => m.ProcessedOnUtc != null && m.ProcessedOnUtc < cutoff && m.DeadLetteredOnUtc == null)
                .ExecuteDeleteAsync();

            if (deleted > 0)
                LogDeleted(logger, deleted, RetentionPeriod.Days);

            var deadLetterCutoff = now - TimeSpan.FromDays(_options.DeadLetterRetentionDays);
            var expiredDeadLetters = await db.OutboxMessages
                .Where(m => m.DeadLetteredOnUtc != null && m.DeadLetteredOnUtc < deadLetterCutoff)
                .ExecuteDeleteAsync();

            if (expiredDeadLetters > 0)
                LogDeadLettersDeleted(logger, expiredDeadLetters, _options.DeadLetterRetentionDays);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Deleted {Count} processed outbox messages older than {Days} days")]
    private static partial void LogDeleted(ILogger logger, int count, int days);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Deleted {Count} dead-lettered outbox messages older than {Days} days without replay")]
    private static partial void LogDeadLettersDeleted(ILogger logger, int count, int days);
}
