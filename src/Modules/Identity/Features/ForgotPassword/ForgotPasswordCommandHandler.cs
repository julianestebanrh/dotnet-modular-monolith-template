using System.Text.Json;
using ErrorOr;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using ModularMonolith.Modules.Identity.Domain;
using ModularMonolith.Modules.Identity.Infrastructure.Auth;
using ModularMonolith.Modules.Identity.Infrastructure.Persistence;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Contracts.Events;
using ModularMonolith.Shared.Infrastructure.Outbox;

namespace ModularMonolith.Modules.Identity.Features.ForgotPassword;

internal sealed class ForgotPasswordCommandHandler(
    UserManager<ApplicationUser> userManager,
    IdentityModuleDbContext dbContext,
    IOptions<AppSettings> appSettings) : ICommandHandler<ForgotPasswordCommand, Success>
{
    public async Task<ErrorOr<Success>> Handle(ForgotPasswordCommand command, CancellationToken ct)
    {
        // ALWAYS return Success — never reveal whether email exists (anti-enumeration)
        var user = await userManager.FindByEmailAsync(command.Email);
        if (user is null)
            return Result.Success;

        var resetToken = await userManager.GeneratePasswordResetTokenAsync(user);
        var baseUrl = appSettings.Value.BaseUrl;

        // ApplicationUser does not inherit Entity<TId>, so write outbox message directly
        var @event = new PasswordResetRequestedEvent(
            user.Id,
            user.Email!,
            user.UserName!,
            resetToken,
            baseUrl);

        dbContext.OutboxMessages.Add(new OutboxMessage
        {
            Id = Guid.NewGuid(),
            Type = typeof(PasswordResetRequestedEvent).AssemblyQualifiedName
                ?? typeof(PasswordResetRequestedEvent).Name,
            Content = JsonSerializer.Serialize(@event),
            OccurredOnUtc = DateTime.UtcNow
        });

        await dbContext.SaveChangesAsync(ct);

        return Result.Success;
    }
}
