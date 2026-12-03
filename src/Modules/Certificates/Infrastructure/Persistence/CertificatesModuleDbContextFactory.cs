using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.Configuration;

namespace ModularMonolith.Modules.Certificates.Infrastructure.Persistence;

/// <summary>Builds migrations without starting the host or its optional dependencies.</summary>
internal sealed class CertificatesModuleDbContextFactory : IDesignTimeDbContextFactory<CertificatesModuleDbContext>
{
    public CertificatesModuleDbContext CreateDbContext(string[] args)
    {
        var configuration = new ConfigurationBuilder()
            .AddEnvironmentVariables()
            .AddCommandLine(args)
            .Build();
        var connectionString = configuration.GetConnectionString("appdb")
            ?? "Host=localhost;Database=modular_monolith_dev;Username=postgres;Password=postgres";
        var options = new DbContextOptionsBuilder<CertificatesModuleDbContext>()
            .UseNpgsql(connectionString, npgsql => npgsql.EnableRetryOnFailure())
            .UseSnakeCaseNamingConvention();
        return new CertificatesModuleDbContext(options.Options);
    }
}
