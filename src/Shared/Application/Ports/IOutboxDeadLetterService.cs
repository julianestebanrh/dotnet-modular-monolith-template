using ErrorOr;

namespace ModularMonolith.Shared.Application.Ports;

/// <summary>
/// Inspects and replays dead-lettered Outbox messages across every module context. Implemented by
/// Shared.Infrastructure; consumed by the Administration module's admin endpoints.
/// </summary>
public interface IOutboxDeadLetterService
{
    Task<IReadOnlyList<DeadLetterMessageDto>> ListAsync(int take, CancellationToken ct = default);

    /// <summary>
    /// Makes a dead-lettered message eligible for delivery again with a fresh retry budget. Handlers that already
    /// succeeded for it are skipped by the Inbox; the others run again, so they must be idempotent.
    /// </summary>
    Task<ErrorOr<Success>> ReplayAsync(Guid messageId, CancellationToken ct = default);
}

/// <summary>Never carries the payload: it may hold personal data and redacted credentials.</summary>
public sealed record DeadLetterMessageDto(
    Guid Id,
    string Context,
    string Type,
    string? Error,
    int RetryCount,
    DateTime OccurredOnUtc,
    DateTime DeadLetteredOnUtc,
    bool Replayable);
