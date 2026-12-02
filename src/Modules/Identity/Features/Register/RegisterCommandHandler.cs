using ErrorOr;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using ModularMonolith.Modules.Identity.Domain;
using ModularMonolith.Modules.Identity.Infrastructure.Auth;
using ModularMonolith.Modules.Identity.Infrastructure.Persistence;
using ModularMonolith.Modules.Identity.Shared;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Application.Constants;
using ModularMonolith.Shared.Contracts.Events;
using ModularMonolith.Shared.Infrastructure.Metrics;
using ModularMonolith.Shared.Infrastructure.Outbox;

namespace ModularMonolith.Modules.Identity.Features.Register;

internal sealed class RegisterCommandHandler(
    UserManager<ApplicationUser> userManager,
    IdentityModuleDbContext dbContext,
    IOptions<AppSettings> appSettings,
    ModularMonolithMetrics metrics,
    TimeProvider timeProvider) : ICommandHandler<RegisterCommand, RegisterResponse>
{
    public async Task<ErrorOr<RegisterResponse>> Handle(RegisterCommand command, CancellationToken ct)
    {
        var existing = await userManager.FindByEmailAsync(command.Email);
        if (existing is not null)
            return IdentityErrors.EmailAlreadyExists;

        // UserManager saves on its own (CreateAsync, AddToRoleAsync), so the user, its role and the
        // Outbox rows would otherwise be separate commits. One explicit transaction, run through EF's
        // execution strategy (EnableRetryOnFailure forbids a bare BeginTransaction), makes them atomic.
        // UserManager's store shares this scoped DbContext, so it joins the transaction.
        var strategy = dbContext.Database.CreateExecutionStrategy();
        var outcome = await strategy.ExecuteAsync(async () =>
        {
            // The strategy may re-run this delegate after a transient failure: start from a clean tracker.
            dbContext.ChangeTracker.Clear();
            await using var transaction = await dbContext.Database.BeginTransactionAsync(ct);

            var utcNow = timeProvider.GetUtcNow().UtcDateTime;
            var user = ApplicationUser.Create(command.Email, command.UserName, utcNow);

            var result = await userManager.CreateAsync(user, command.Password);
            if (!result.Succeeded)
            {
                var errors = result.Errors
                    .Select(e => Error.Validation(e.Code, e.Description))
                    .ToList();
                return (ErrorOr<RegisterResponse>)errors;
            }

            var roleResult = await userManager.AddToRoleAsync(user, Roles.User);
            if (!roleResult.Succeeded)
            {
                // Leaving the transaction uncommitted rolls the new user back too.
                return (ErrorOr<RegisterResponse>)roleResult.Errors
                    .Select(e => Error.Validation(e.Code, e.Description))
                    .ToList();
            }

            // Generate confirmation token for email verification
            var confirmationToken = await userManager.GenerateEmailConfirmationTokenAsync(user);
            var baseUrl = appSettings.Value.BaseUrl;

            // ApplicationUser does not inherit Entity<TId> (inherits IdentityUser<Guid>),
            // so we cannot call RaiseDomainEvent. The Outbox rows join the transaction above.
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

            dbContext.Enqueue(userRegisteredEvent, utcNow);
            dbContext.Enqueue(emailConfirmationEvent, utcNow);

            await dbContext.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);

            return new RegisterResponse(user.Id);
        });

        // Counted once, after the commit: the strategy may re-run the delegate above on a transient failure.
        if (!outcome.IsError)
            metrics.RecordUserRegistered();

        return outcome;
    }
}
