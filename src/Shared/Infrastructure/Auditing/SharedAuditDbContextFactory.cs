using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.Configuration;

namespace ModularMonolith.Shared.Infrastructure.Auditing;

/// <summary>Creates the shared context for EF tooling without starting the API host.</summary>
internal sealed class SharedAuditDbContextFactory : IDesignTimeDbContextFactory<SharedAuditDbContext>
{
    public SharedAuditDbContext CreateDbContext(string[] args)
    {
        var configuration = new ConfigurationBuilder()
            .AddEnvironmentVariables()
            .AddCommandLine(args)
            .Build();

        var connectionString = configuration.GetConnectionString("appdb")
            ?? "Host=localhost;Database=modularmonolith;Username=postgres;Password=postgres";

        var options = new DbContextOptionsBuilder<SharedAuditDbContext>()
            .UseNpgsql(connectionString, npgsql => npgsql.EnableRetryOnFailure())
            .UseSnakeCaseNamingConvention()
            .Options;

        return new SharedAuditDbContext(options);
    }
}
