using ErrorOr;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using ModularMonolith.Modules.Identity.Domain;
using ModularMonolith.Modules.Identity.Infrastructure.Auth;
using ModularMonolith.Modules.Identity.Infrastructure.Persistence;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Contracts.Events;
using ModularMonolith.Shared.Infrastructure.Outbox;

namespace ModularMonolith.Modules.Identity.Features.ResendConfirmation;

internal sealed class ResendConfirmationCommandHandler(
    UserManager<ApplicationUser> userManager,
    IdentityModuleDbContext dbContext,
    IOptions<AppSettings> appSettings,
    TimeProvider timeProvider) : ICommandHandler<ResendConfirmationCommand, Success>
{
    public async Task<ErrorOr<Success>> Handle(ResendConfirmationCommand command, CancellationToken ct)
    {
        // Like ForgotPassword, return the same result for every account state.
        // This does not equalize the token-generation and persistence latency.
        var user = await userManager.FindByEmailAsync(command.Email);
        if (user is null || user.EmailConfirmed || user.AnonymizedAt.HasValue)
            return Result.Success;

        var token = await userManager.GenerateEmailConfirmationTokenAsync(user);
        var @event = new EmailConfirmationRequestedEvent(
            user.Id,
            user.Email!,
            user.UserName!,
            token,
            appSettings.Value.BaseUrl);

        dbContext.OutboxMessages.Add(OutboxMessage.Create(@event, timeProvider.GetUtcNow().UtcDateTime));
        await dbContext.SaveChangesAsync(ct);

        return Result.Success;
    }
}
