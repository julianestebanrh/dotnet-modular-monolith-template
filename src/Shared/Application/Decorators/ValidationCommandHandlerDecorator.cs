using ErrorOr;
using FluentValidation;
using ModularMonolith.Shared.Application.Abstractions;

namespace ModularMonolith.Shared.Application.Decorators;

internal sealed class ValidationCommandHandlerDecorator<TCommand, TResult>(
    ICommandHandler<TCommand, TResult> inner,
    IEnumerable<IValidator<TCommand>> validators)
    : ICommandHandler<TCommand, TResult>
    where TCommand : ICommand<TResult>
{
    public async Task<ErrorOr<TResult>> Handle(TCommand command, CancellationToken ct)
    {
        if (!validators.Any())
            return await inner.Handle(command, ct);

        var context = new ValidationContext<TCommand>(command);
        var failures = (await Task.WhenAll(
            validators.Select(v => v.ValidateAsync(context, ct))))
            .SelectMany(r => r.Errors)
            .Where(f => f is not null)
            .ToList();

        if (failures.Count > 0)
        {
            var errors = failures
                .Select(f => Error.Validation(f.PropertyName, f.ErrorMessage))
                .ToList();

            return errors;
        }

        return await inner.Handle(command, ct);
    }
}
