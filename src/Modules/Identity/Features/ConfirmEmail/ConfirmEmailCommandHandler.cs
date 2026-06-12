using ErrorOr;
using Microsoft.AspNetCore.Identity;
using ModularMonolith.Modules.Identity.Domain;
using ModularMonolith.Modules.Identity.Shared;
using ModularMonolith.Shared.Application.Abstractions;

namespace ModularMonolith.Modules.Identity.Features.ConfirmEmail;

internal sealed class ConfirmEmailCommandHandler(
    UserManager<ApplicationUser> userManager) : ICommandHandler<ConfirmEmailCommand, Success>
{
    public async Task<ErrorOr<Success>> Handle(ConfirmEmailCommand command, CancellationToken ct)
    {
        var user = await userManager.FindByEmailAsync(command.Email);
        if (user is null)
            return IdentityErrors.InvalidToken;

        var result = await userManager.ConfirmEmailAsync(user, command.Token);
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
