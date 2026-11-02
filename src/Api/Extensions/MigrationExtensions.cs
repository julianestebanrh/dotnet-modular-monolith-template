using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using ModularMonolith.Api.Infrastructure;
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

        // Resolve options here as migration precedes Host.StartAsync/ValidateOnStart.
        var options = sp.GetRequiredService<IOptions<StartupMigrationOptions>>().Value;
        var shared = sp.GetRequiredService<SharedAuditDbContext>();
        // Reuse the configured context's connection string (including Aspire/configuration providers).
        // Npgsql is available transitively; no additional provider/package registration is needed.
        await using var startupLock = await StartupMigrationLock.AcquireAsync(
            shared.Database.GetDbConnection().ConnectionString,
            TimeSpan.FromSeconds(options.LockTimeoutSeconds), app.Logger);

        await shared.Database.MigrateAsync();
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
