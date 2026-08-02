using ErrorOr;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Application.Ports;

namespace ModularMonolith.Shared.Application.Pipeline;

internal sealed class AuditCommandHandlerDecorator<TCommand, TResult>(
    ICommandHandler<TCommand, TResult> inner,
    IAuditLogService? auditLog,
    ICurrentUser? currentUser)
    : ICommandHandler<TCommand, TResult>
    where TCommand : ICommand<TResult>
{
    public async Task<ErrorOr<TResult>> Handle(TCommand command, CancellationToken ct)
    {
        var result = await inner.Handle(command, ct);

        // Audit by default. Commands opt out only by implementing ISkipAudit.
        // Both success and failure are audited (REQ-AL-01).
        // Sensitive properties are redacted before the data is serialized (REQ-AL-02).
        if (auditLog is not null && command is not ISkipAudit)
        {
            var redactedData = SensitiveDataRedactor.Redact(command);
            var outcome = result.IsError ? "failure" : "success";

            await auditLog.LogAsync(
                action: typeof(TCommand).Name,
                entityType: typeof(TCommand).Name,
                userId: currentUser?.UserId ?? Guid.Empty,
                data: redactedData,
                outcome: outcome,
                ct: ct);
        }

        return result;
    }
}
