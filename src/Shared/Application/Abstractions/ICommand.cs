using ErrorOr;

namespace ModularMonolith.Shared.Application.Abstractions;

public interface ICommand<TResult>;

public interface ICommandHandler<TCommand, TResult>
    where TCommand : ICommand<TResult>
{
    Task<ErrorOr<TResult>> Handle(TCommand command, CancellationToken ct);
}
