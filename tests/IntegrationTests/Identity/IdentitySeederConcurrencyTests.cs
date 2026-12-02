using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModularMonolith.IntegrationTests.Infrastructure;
using ModularMonolith.Modules.Identity.Infrastructure.Persistence;
using ModularMonolith.Modules.Identity.Infrastructure.Seeders;
using ModularMonolith.Shared.Application.Constants;

namespace ModularMonolith.IntegrationTests.Identity;

[Collection("Integration")]
public sealed class IdentitySeederConcurrencyTests(IntegrationTestFixture fixture)
{
    // Regression guard, not a reproduced defect: concurrent replicas cannot duplicate claims because
    // RoleManager.AddClaimAsync also updates the role row, whose ConcurrencyStamp makes the losing writer's
    // whole save (claim insert included) fail. If seeding ever stops going through RoleManager, this fails.
    [Fact]
    public async Task ConcurrentSeeding_NeverDuplicatesRolePermissionClaims()
    {
        // Several replicas starting together, each with its own scope, context and connection; repeated so a
        // narrow read-before-write window has many chances to be hit.
        for (var round = 0; round < 3; round++)
        {
            using (var scope = fixture.CreateScope())
                await scope.ServiceProvider.GetRequiredService<IdentityModuleDbContext>().RoleClaims
                    .Where(c => c.ClaimType == "permissions").ExecuteDeleteAsync();

            // Release every replica at the same instant so their read-before-write windows overlap.
            using var start = new ManualResetEventSlim(false);
            var replicas = Enumerable.Range(0, 16).Select(_ => Task.Run(async () =>
            {
                using var scope = fixture.CreateScope();
                var seeder = scope.ServiceProvider.GetRequiredService<IdentitySeeder>();
                start.Wait();
                await seeder.SeedAsync();
            })).ToList();
            await Task.Delay(200);
            start.Set();
            await Task.WhenAll(replicas);

            await AssertNoDuplicatesAsync();
        }
    }

    private async Task AssertNoDuplicatesAsync()
    {
        using var verify = fixture.CreateScope();
        var db = verify.ServiceProvider.GetRequiredService<IdentityModuleDbContext>();
        var roles = await db.Roles.AsNoTracking().ToDictionaryAsync(r => r.Id, r => r.Name!);
        var claims = await db.RoleClaims.AsNoTracking().Where(c => c.ClaimType == "permissions").ToListAsync();
        foreach (var (roleName, permissions) in RolePermissions.Mapping)
        {
            var seeded = claims.Where(c => roles[c.RoleId] == roleName).Select(c => c.ClaimValue).ToList();
            seeded.Should().BeEquivalentTo(permissions, $"role {roleName} must hold each permission exactly once");
        }
    }
}
