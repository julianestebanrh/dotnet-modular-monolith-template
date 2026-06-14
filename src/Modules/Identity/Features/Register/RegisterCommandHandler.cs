using ErrorOr;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using ModularMonolith.Modules.Identity.Domain;
using ModularMonolith.Modules.Identity.Infrastructure.Auth;
using ModularMonolith.Modules.Identity.Infrastructure.Persistence;
using ModularMonolith.Modules.Identity.Shared;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Application.Constants;
using ModularMonolith.Shared.Contracts.Events;
using ModularMonolith.Shared.Infrastructure.Outbox;

namespace ModularMonolith.Modules.Identity.Features.Register;

internal sealed class RegisterCommandHandler(
    UserManager<ApplicationUser> userManager,
    IdentityModuleDbContext dbContext,
    IOptions<AppSettings> appSettings,
    TimeProvider timeProvider) : ICommandHandler<RegisterCommand, RegisterResponse>
{
    public async Task<ErrorOr<RegisterResponse>> Handle(RegisterCommand command, CancellationToken ct)
    {
        var existing = await userManager.FindByEmailAsync(command.Email);
        if (existing is not null)
            return IdentityErrors.EmailAlreadyExists;

        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        var user = ApplicationUser.Create(command.Email, command.UserName, utcNow);

        var result = await userManager.CreateAsync(user, command.Password);
        if (!result.Succeeded)
        {
            var errors = result.Errors
                .Select(e => Error.Validation(e.Code, e.Description))
                .ToList();
            return errors;
        }

        await userManager.AddToRoleAsync(user, Roles.User);

        // Generate confirmation token for email verification
        var confirmationToken = await userManager.GenerateEmailConfirmationTokenAsync(user);
        var baseUrl = appSettings.Value.BaseUrl;

        // ApplicationUser does not inherit Entity<TId> (inherits IdentityUser<Guid>),
        // so we cannot call RaiseDomainEvent. Write outbox messages directly in the same transaction.
        var userRegisteredEvent = new UserRegisteredEvent(
            user.Id,
            user.Email!,
            user.UserName!,
            confirmationToken,
            baseUrl);

        var emailConfirmationEvent = new EmailConfirmationRequestedEvent(
            user.Id,
            user.Email!,
            user.UserName!,
            confirmationToken,
            baseUrl);

        dbContext.OutboxMessages.AddRange(
            OutboxMessage.Create(userRegisteredEvent, utcNow),
            OutboxMessage.Create(emailConfirmationEvent, utcNow));

        await dbContext.SaveChangesAsync(ct);

        return new RegisterResponse(user.Id);
    }
}
