using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.Configuration;

namespace ModularMonolith.Modules.Files.Infrastructure.Persistence;

/// <summary>Builds migrations without starting the host or requiring a storage provider.</summary>
internal sealed class FilesModuleDbContextFactory : IDesignTimeDbContextFactory<FilesModuleDbContext>
{
    public FilesModuleDbContext CreateDbContext(string[] args)
    {
        var configuration = new ConfigurationBuilder()
            .AddEnvironmentVariables()
            .AddCommandLine(args)
            .Build();
        var connectionString = configuration.GetConnectionString("appdb")
            ?? "Host=localhost;Database=modular_monolith_dev;Username=postgres;Password=postgres";
        var options = new DbContextOptionsBuilder<FilesModuleDbContext>()
            .UseNpgsql(connectionString, npgsql => npgsql.EnableRetryOnFailure())
            .UseSnakeCaseNamingConvention();
        return new FilesModuleDbContext(options.Options);
    }
}
