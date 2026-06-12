using FluentValidation;

namespace ModularMonolith.Modules.Example.Features.DeleteItem;

internal sealed class DeleteItemCommandValidator : AbstractValidator<DeleteItemCommand>
{
    public DeleteItemCommandValidator()
    {
        RuleFor(x => x.ItemId)
            .NotEmpty();
    }
}
