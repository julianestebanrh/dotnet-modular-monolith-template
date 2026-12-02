using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModularMonolith.Modules.Identity.Infrastructure.Persistence;

namespace ModularMonolith.Modules.Identity.Infrastructure.Jobs;

/// <summary>Daily cleanup, retaining a one-hour margin beyond JWT lifetime validation (zero clock skew).</summary>
public sealed partial class CleanupRevokedAccessTokensJob(
    IServiceScopeFactory scopeFactory,
    ILogger<CleanupRevokedAccessTokensJob> logger,
    TimeProvider timeProvider)
{
    public async Task Execute()
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityModuleDbContext>();
        var cutoff = timeProvider.GetUtcNow().UtcDateTime.AddHours(-1);
        var deleted = await db.RevokedAccessTokens.Where(t => t.ExpiresAtUtc < cutoff).ExecuteDeleteAsync();
        if (deleted > 0) LogDeleted(logger, deleted);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Deleted {Count} expired access-token revocations")]
    private static partial void LogDeleted(ILogger logger, int count);
}
