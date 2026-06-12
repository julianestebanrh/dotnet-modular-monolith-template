using ErrorOr;
using Microsoft.EntityFrameworkCore;
using ModularMonolith.Modules.Identity.Infrastructure.Persistence;
using ModularMonolith.Shared.Application.Abstractions;

namespace ModularMonolith.Modules.Identity.Features.Logout;

internal sealed class LogoutCommandHandler(
    IdentityModuleDbContext dbContext,
    TimeProvider timeProvider) : ICommandHandler<LogoutCommand, Success>
{
    public async Task<ErrorOr<Success>> Handle(LogoutCommand command, CancellationToken ct)
    {
        // Tokens are stored hashed — hash the presented value before lookup
        var tokenHash = Domain.RefreshToken.HashToken(command.RefreshToken);
        var refreshToken = await dbContext.RefreshTokens
            .FirstOrDefaultAsync(t => t.Token == tokenHash, ct);

        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        if (refreshToken is not null && refreshToken.IsActive(utcNow))
            refreshToken.Revoke(utcNow);

        await dbContext.SaveChangesAsync(ct);

        return Result.Success;
    }
}
