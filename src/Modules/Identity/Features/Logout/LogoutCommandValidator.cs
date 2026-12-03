using FluentValidation;

namespace ModularMonolith.Modules.Identity.Features.Logout;

internal sealed class LogoutCommandValidator : AbstractValidator<LogoutCommand>
{
    public LogoutCommandValidator()
    {
        RuleFor(x => x.RefreshToken)
            .NotEmpty();

        // JwtId and JwtExpiresAt are optional — the endpoint passes them when available, but
        // a request without a JTI claim (an edge case in the JWT bearer pipeline) is still
        // a valid logout. The handler guards against missing values before calling the
        // revocation service.
    }
}
