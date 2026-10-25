using ErrorOr;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using ModularMonolith.Modules.Identity.Domain;
using ModularMonolith.Modules.Identity.Infrastructure.Persistence;
using ModularMonolith.Modules.Identity.Shared;
using ModularMonolith.Shared.Application.Abstractions;

namespace ModularMonolith.Modules.Identity.Features.ResetPassword;

internal sealed class ResetPasswordCommandHandler(
    UserManager<ApplicationUser> userManager,
    IdentityModuleDbContext dbContext,
    TimeProvider timeProvider) : ICommandHandler<ResetPasswordCommand, Success>
{
    public async Task<ErrorOr<Success>> Handle(ResetPasswordCommand command, CancellationToken ct)
    {
        var user = await userManager.FindByEmailAsync(command.Email);
        if (user is null)
            // Anti-enumeration: collapse "email not registered" into the SAME generic error as a
            // real account receiving an invalid token — otherwise an attacker can probe candidate
            // emails by comparing the two response bodies. See ConfirmEmailCommandHandler for the
            // same pattern.
            return IdentityErrors.InvalidToken;

        var result = await userManager.ResetPasswordAsync(user, command.Token, command.NewPassword);
        if (!result.Succeeded)
        {
            // Identity framework returns Code="InvalidToken" (from IdentityErrorDescriber.InvalidToken)
            // when the reset token itself is invalid or expired. In that case the caller has NOT
            // proven possession of a real emailed reset link, so revealing it would let an attacker
            // confirm the email exists. Collapse to the same generic error as the not-found branch.
            if (result.Errors.Any(e => e.Code == "InvalidToken"))
                return IdentityErrors.InvalidToken;

            // Token was valid — the caller already proved possession of the real emailed reset link,
            // so leaking specific password-policy feedback (PasswordRequiresUpper, PasswordTooShort,
            // etc.) reveals nothing new about the account and helps the legitimate user recover.
            var errors = result.Errors
                .Select(e => Error.Validation(e.Code, e.Description))
                .ToList();
            return errors;
        }

        // A reset means the old credentials may be compromised: end every refresh session so a
        // stolen refresh token cannot outlive the password it was issued under.
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        var activeTokens = await dbContext.RefreshTokens
            .Where(t => t.UserId == user.Id && t.RevokedAt == null)
            .ToListAsync(ct);

        foreach (var token in activeTokens)
            token.Revoke(utcNow);

        await dbContext.SaveChangesAsync(ct);

        return Result.Success;
    }
}

