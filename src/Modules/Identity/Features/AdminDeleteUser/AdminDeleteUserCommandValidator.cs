using FluentValidation;

namespace ModularMonolith.Modules.Identity.Features.AdminDeleteUser;

internal sealed class AdminDeleteUserCommandValidator : AbstractValidator<AdminDeleteUserCommand>
{
    public AdminDeleteUserCommandValidator()
    {
        RuleFor(x => x.TargetUserId)
            .NotEmpty();
    }
}