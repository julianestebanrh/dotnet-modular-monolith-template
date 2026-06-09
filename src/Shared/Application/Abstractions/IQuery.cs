using ErrorOr;

namespace ModularMonolith.Shared.Application.Abstractions;

public interface IQuery<TResult>;

public interface IQueryHandler<TQuery, TResult>
    where TQuery : IQuery<TResult>
{
    Task<ErrorOr<TResult>> Handle(TQuery query, CancellationToken ct);
}
