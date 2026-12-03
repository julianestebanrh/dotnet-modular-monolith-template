using FluentValidation;

namespace ModularMonolith.Modules.Administration.Features.ReplayDeadLetter;

internal sealed class ReplayDeadLetterCommandValidator : AbstractValidator<ReplayDeadLetterCommand>
{
    public ReplayDeadLetterCommandValidator()
    {
        RuleFor(x => x.MessageId).NotEmpty();
    }
}
