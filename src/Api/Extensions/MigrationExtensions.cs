using Microsoft.EntityFrameworkCore;
using ModularMonolith.Modules.Identity.Infrastructure.Persistence;
using ModularMonolith.Modules.Identity.Infrastructure.Seeders;
using ModularMonolith.Modules.Notifications.Infrastructure.Persistence;
using ModularMonolith.Shared.Infrastructure.Auditing;
using ModularMonolith.Shared.Infrastructure.Saga;
#if (ExampleModule)
using ModularMonolith.Modules.Example.Infrastructure.Persistence;
#endif

namespace ModularMonolith.Api.Extensions;

internal static class MigrationExtensions
{
    public static async Task MigrateAndSeedAsync(this WebApplication app)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var sp = scope.ServiceProvider;

        await sp.GetRequiredService<SharedAuditDbContext>().Database.MigrateAsync();
        await sp.GetRequiredService<SagaModuleDbContext>().Database.MigrateAsync();
        await sp.GetRequiredService<IdentityModuleDbContext>().Database.MigrateAsync();
        await sp.GetRequiredService<NotificationsModuleDbContext>().Database.MigrateAsync();

#if (ExampleModule)
        await sp.GetRequiredService<ExampleModuleDbContext>().Database.MigrateAsync();
#endif

        var seeder = sp.GetRequiredService<IdentitySeeder>();
        await seeder.SeedAsync();
    }
}
