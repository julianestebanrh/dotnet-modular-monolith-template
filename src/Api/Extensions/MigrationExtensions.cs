using Microsoft.EntityFrameworkCore;
using ModularMonolith.Modules.Identity.Infrastructure.Persistence;
using ModularMonolith.Modules.Identity.Infrastructure.Seeders;
using ModularMonolith.Shared.Infrastructure.Auditing;
#if (Saga)
using ModularMonolith.Modules.Notifications.Infrastructure.Persistence;
using ModularMonolith.Shared.Infrastructure.Saga;
#endif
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
#if (Saga)
        await sp.GetRequiredService<SagaModuleDbContext>().Database.MigrateAsync();
#endif
        await sp.GetRequiredService<IdentityModuleDbContext>().Database.MigrateAsync();
#if (Saga)
        await sp.GetRequiredService<NotificationsModuleDbContext>().Database.MigrateAsync();
#endif

#if (ExampleModule)
        await sp.GetRequiredService<ExampleModuleDbContext>().Database.MigrateAsync();
#endif

        var seeder = sp.GetRequiredService<IdentitySeeder>();
        await seeder.SeedAsync();
    }
}
