using ErrorOr;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Application.Ports;

namespace ModularMonolith.Shared.Application.Pipeline;

internal sealed class AuditCommandHandlerDecorator<TCommand, TResult>(
    ICommandHandler<TCommand, TResult> inner,
    IAuditLogService? auditLog)
    : ICommandHandler<TCommand, TResult>
    where TCommand : ICommand<TResult>
{
    public async Task<ErrorOr<TResult>> Handle(TCommand command, CancellationToken ct)
    {
        if (auditLog is not null && command is IAuditableCommand)
        {
            await auditLog.LogAsync(
                action: typeof(TCommand).Name,
                userId: Guid.Empty,
                data: command,
                ct: ct);
        }

        return await inner.Handle(command, ct);
    }
}
