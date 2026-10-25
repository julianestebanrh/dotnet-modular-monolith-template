using ErrorOr;
using Microsoft.Extensions.Logging;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Application.Ports;

namespace ModularMonolith.Shared.Application.Pipeline;

/// <summary>
/// Audits are best effort: the command has already committed by the time the log is written, so a
/// cancelled request or a failing audit store must neither drop the record (the audit uses
/// <see cref="CancellationToken.None"/>) nor turn a committed command into an error response.
/// </summary>
internal sealed partial class AuditCommandHandlerDecorator<TCommand, TResult>(
    ICommandHandler<TCommand, TResult> inner,
    IAuditLogService? auditLog,
    ICurrentUser? currentUser,
    ILogger? logger = null)
    : ICommandHandler<TCommand, TResult>
    where TCommand : ICommand<TResult>
{
    public async Task<ErrorOr<TResult>> Handle(TCommand command, CancellationToken ct)
    {
        ErrorOr<TResult> result;
        try
        {
            result = await inner.Handle(command, ct);
        }
        catch (Exception)
        {
            await TryAuditAsync(command, "failure");
            throw;
        }

        await TryAuditAsync(command, result.IsError ? "failure" : "success");
        return result;
    }

    private async Task TryAuditAsync(TCommand command, string outcome)
    {
        // Audit by default. Commands opt out only by implementing ISkipAudit.
        // Both success and failure are audited (REQ-AL-01).
        // Sensitive properties are redacted before the data is serialized (REQ-AL-02).
        if (auditLog is null || command is ISkipAudit)
            return;

        try
        {
            await auditLog.LogAsync(
                action: typeof(TCommand).Name,
                entityType: typeof(TCommand).Name,
                userId: currentUser?.UserId ?? Guid.Empty,
                data: SensitiveDataRedactor.Redact(command),
                outcome: outcome,
                ct: CancellationToken.None);
        }
        catch (Exception ex)
        {
            // Never log the command or exception message: both can carry user data.
            if (logger is not null)
                LogAuditFailed(logger, typeof(TCommand).Name, ex.GetType().Name);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Audit write failed for {Command}: {ExceptionType}")]
    private static partial void LogAuditFailed(ILogger logger, string command, string exceptionType);
}
