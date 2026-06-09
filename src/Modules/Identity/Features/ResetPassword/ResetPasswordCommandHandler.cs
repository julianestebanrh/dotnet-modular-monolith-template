using ErrorOr;
using Microsoft.AspNetCore.Identity;
using ModularMonolith.Modules.Identity.Domain;
using ModularMonolith.Modules.Identity.Shared;
using ModularMonolith.Shared.Application.Abstractions;

namespace ModularMonolith.Modules.Identity.Features.ResetPassword;

internal sealed class ResetPasswordCommandHandler(
    UserManager<ApplicationUser> userManager) : ICommandHandler<ResetPasswordCommand, Success>
{
    public async Task<ErrorOr<Success>> Handle(ResetPasswordCommand command, CancellationToken ct)
    {
        var user = await userManager.FindByEmailAsync(command.Email);
        if (user is null)
            return IdentityErrors.InvalidCredentials;

        var result = await userManager.ResetPasswordAsync(user, command.Token, command.NewPassword);
        if (!result.Succeeded)
        {
            var errors = result.Errors
                .Select(e => Error.Validation(e.Code, e.Description))
                .ToList();
            return errors;
        }

        return Result.Success;
    }
}
