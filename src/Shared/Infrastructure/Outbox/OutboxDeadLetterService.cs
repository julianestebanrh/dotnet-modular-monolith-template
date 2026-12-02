using ErrorOr;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using ModularMonolith.Shared.Application.Ports;

namespace ModularMonolith.Shared.Infrastructure.Outbox;

/// <summary>
/// Dead-letter inspection and replay over every registered <see cref="IOutboxContext"/>.
/// Credential-bearing events (<c>[OutboxEncrypted]</c> fields) are redacted when they are dead-lettered, so they
/// cannot be replayed: the user repeats the original request instead (resend confirmation, forgot password).
/// </summary>
public sealed partial class OutboxDeadLetterService(
    IEnumerable<IOutboxContext> contexts,
    OutboxPayloadProtector protector,
    TimeProvider timeProvider,
    ILogger<OutboxDeadLetterService> logger) : IOutboxDeadLetterService
{
    private const int MaxErrorLength = 2000;

    public async Task<IReadOnlyList<DeadLetterMessageDto>> ListAsync(int take, CancellationToken ct = default)
    {
        var result = new List<DeadLetterMessageDto>();
        foreach (var db in contexts)
        {
            var context = ContextName(db);
            var rows = await db.OutboxMessages
                .AsNoTracking()
                .Where(m => m.DeadLetteredOnUtc != null)
                .OrderByDescending(m => m.DeadLetteredOnUtc)
                .Take(take)
                .Select(m => new { m.Id, m.Type, m.Error, m.RetryCount, m.OccurredOnUtc, m.DeadLetteredOnUtc })
                .ToListAsync(ct);

            result.AddRange(rows.Select(m => new DeadLetterMessageDto(
                m.Id, context, m.Type, m.Error, m.RetryCount, m.OccurredOnUtc, m.DeadLetteredOnUtc!.Value,
                Replayable: OutboxEventTypeResolver.Resolve(m.Type) is not null && !protector.HasEncryptedFields(m.Type))));
        }

        return result.OrderByDescending(m => m.DeadLetteredOnUtc).Take(take).ToList();
    }

    public async Task<ErrorOr<Success>> ReplayAsync(Guid messageId, CancellationToken ct = default)
    {
        foreach (var db in contexts)
        {
            var message = await db.OutboxMessages.SingleOrDefaultAsync(m => m.Id == messageId, ct);
            if (message is null)
                continue;

            if (message.DeadLetteredOnUtc is null)
                return Error.Conflict("Outbox.NotDeadLettered", "The message is not dead-lettered.");

            if (OutboxEventTypeResolver.Resolve(message.Type) is null)
                return Error.Conflict("Outbox.UnknownType",
                    "The event type is not known to this version; deploy the consumer before replaying.");

            if (protector.HasEncryptedFields(message.Type))
                return Error.Conflict("Outbox.RedactedCredentials",
                    "The event carried credentials that were redacted when it was dead-lettered; the user must repeat the original request.");

            var previous = message.Error;
            message.ProcessedOnUtc = null;
            message.DeadLetteredOnUtc = null;
            message.LockedUntilUtc = null;
            message.RetryCount = 0;
            message.Error = Truncate($"Replayed at {timeProvider.GetUtcNow().UtcDateTime:O}; last error: {previous}");
            await db.SaveChangesAsync(ct);

            LogReplayed(logger, messageId, ContextName(db));
            return Result.Success;
        }

        return Error.NotFound("Outbox.NotFound", "No Outbox message has that id.");
    }

    private static string Truncate(string value) => value.Length <= MaxErrorLength ? value : value[..MaxErrorLength];

    private static string ContextName(IOutboxContext db)
    {
        var model = ((DbContext)db).Model;
        return model.FindEntityType(typeof(OutboxMessage))?.GetSchema() ?? model.GetDefaultSchema() ?? "default";
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Dead-lettered outbox message {Id} in context {Context} queued for replay")]
    private static partial void LogReplayed(ILogger logger, Guid id, string context);
}
