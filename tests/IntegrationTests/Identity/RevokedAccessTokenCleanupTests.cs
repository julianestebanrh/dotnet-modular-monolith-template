using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModularMonolith.IntegrationTests.Infrastructure;
using ModularMonolith.Modules.Identity.Domain;
using ModularMonolith.Modules.Identity.Infrastructure.Auth;
using ModularMonolith.Modules.Identity.Infrastructure.Jobs;
using ModularMonolith.Modules.Identity.Infrastructure.Persistence;

namespace ModularMonolith.IntegrationTests.Identity;

[Collection("Integration")]
public sealed class RevokedAccessTokenCleanupTests(IntegrationTestFixture fixture)
{
    [Fact]
    public async Task Cleanup_DeletesOnlyTokensExpiredMoreThanOneHourAgo()
    {
        var old = Guid.NewGuid().ToString();
        var recent = Guid.NewGuid().ToString();
        var live = Guid.NewGuid().ToString();
        using (var scope = fixture.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IdentityModuleDbContext>();
            var now = scope.ServiceProvider.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime;
            db.RevokedAccessTokens.AddRange(
                RevokedAccessToken.Create(old, now.AddHours(-2), now.AddHours(-3)),
                RevokedAccessToken.Create(recent, now.AddMinutes(-30), now.AddHours(-1)),
                RevokedAccessToken.Create(live, now.AddMinutes(15), now));
            await db.SaveChangesAsync();
            await scope.ServiceProvider.GetRequiredService<CleanupRevokedAccessTokensJob>().Execute();
        }
        using var check = fixture.CreateScope();
        var checker = check.ServiceProvider.GetRequiredService<ITokenRevocationService>();
        (await checker.IsRevokedAsync(old)).Should().BeFalse();
        (await checker.IsRevokedAsync(recent)).Should().BeTrue();
        (await checker.IsRevokedAsync(live)).Should().BeTrue();
        var dbCheck = check.ServiceProvider.GetRequiredService<IdentityModuleDbContext>();
        (await dbCheck.Database.GetAppliedMigrationsAsync()).Should().Contain(m => m.EndsWith("_AddRevokedAccessTokens", StringComparison.Ordinal));
        var entity = dbCheck.Model.FindEntityType(typeof(RevokedAccessToken))!;
        entity.GetSchema().Should().Be("identity");
        entity.FindPrimaryKey()!.Properties.Select(p => p.Name).Should().Equal("Jti");
        entity.GetDeclaredQueryFilters().Should().BeEmpty();
        var primaryKey = await dbCheck.Database.SqlQuery<string>($"""
            SELECT pg_get_constraintdef(oid) AS "Value" FROM pg_constraint
            WHERE conrelid = 'identity.revoked_access_tokens'::regclass AND contype = 'p'
            """).SingleAsync();
        primaryKey.Should().Be("PRIMARY KEY (jti)");
    }
}
