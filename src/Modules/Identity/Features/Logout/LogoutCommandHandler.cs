using ErrorOr;
using Microsoft.EntityFrameworkCore;
using ModularMonolith.Modules.Identity.Infrastructure.Persistence;
using ModularMonolith.Shared.Application.Abstractions;

namespace ModularMonolith.Modules.Identity.Features.Logout;

internal sealed class LogoutCommandHandler(
    IdentityModuleDbContext dbContext) : ICommandHandler<LogoutCommand, Success>
{
    public async Task<ErrorOr<Success>> Handle(LogoutCommand command, CancellationToken ct)
    {
        var refreshToken = await dbContext.RefreshTokens
            .FirstOrDefaultAsync(t => t.Token == command.RefreshToken, ct);

        if (refreshToken is not null && refreshToken.IsActive)
            refreshToken.Revoke();

        await dbContext.SaveChangesAsync(ct);

        return Result.Success;
    }
}
