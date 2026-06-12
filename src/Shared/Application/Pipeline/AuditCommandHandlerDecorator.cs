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

        if (auditLog is not null && command is IAuditableCommand && !result.IsError)
        {
            await auditLog.LogAsync(
                action: typeof(TCommand).Name,
                userId: currentUser?.UserId ?? Guid.Empty,
                data: command,
                ct: ct);
        }

        return result;
    }
}
