using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.Configuration;

namespace ModularMonolith.Modules.Identity.Infrastructure.Persistence;

/// <summary>
/// Design-time factory for EF Core tooling (dotnet ef migrations add / dotnet ef database update).
/// This class is NOT registered in DI — it is only used by EF tooling at design time.
///
/// Usage:
///   cd src/Modules/Identity
///   dotnet ef migrations add Initial --output-dir Infrastructure/Persistence/Migrations
/// </summary>
internal sealed class IdentityModuleDbContextFactory : IDesignTimeDbContextFactory<IdentityModuleDbContext>
{
    public IdentityModuleDbContext CreateDbContext(string[] args)
    {
        var configuration = new ConfigurationBuilder()
            .AddEnvironmentVariables()
            .AddCommandLine(args)
            .Build();

        var connectionString = configuration.GetConnectionString("appdb")
            ?? "Host=localhost;Port=5432;Database=modularmonolith;Username=postgres;Password=postgres";

        var optionsBuilder = new DbContextOptionsBuilder<IdentityModuleDbContext>();
        optionsBuilder
            .UseNpgsql(connectionString)
            .UseSnakeCaseNamingConvention();

        return new IdentityModuleDbContext(optionsBuilder.Options);
    }
}
