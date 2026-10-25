using Microsoft.EntityFrameworkCore;
using ModularMonolith.Modules.Identity.Infrastructure.Persistence;
using ModularMonolith.Modules.Identity.Infrastructure.Seeders;
using ModularMonolith.Shared.Infrastructure.Auditing;
#if (SampleEnabled)
using ModularMonolith.Modules.Certificates.Infrastructure.Persistence;
#endif
#if (IncludePdf)
using ModularMonolith.Modules.Files.Infrastructure.Persistence;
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
        await sp.GetRequiredService<IdentityModuleDbContext>().Database.MigrateAsync();
#if (SampleEnabled)
        await sp.GetRequiredService<CertificatesModuleDbContext>().Database.MigrateAsync();
#endif
#if (IncludePdf)
        await sp.GetRequiredService<FilesModuleDbContext>().Database.MigrateAsync();
#endif

#if (ExampleModule)
        await sp.GetRequiredService<ExampleModuleDbContext>().Database.MigrateAsync();
#endif

        var seeder = sp.GetRequiredService<IdentitySeeder>();
        await seeder.SeedAsync();
    }
}
