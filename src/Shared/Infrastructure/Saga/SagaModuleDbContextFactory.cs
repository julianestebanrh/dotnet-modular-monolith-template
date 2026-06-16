using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.Configuration;

namespace ModularMonolith.Shared.Infrastructure.Saga;

/// <summary>
/// Design-time factory for EF Core migrations.
/// Allows running: dotnet ef migrations add InitialSagaSchema
///   --project src/Shared/Infrastructure
///   --startup-project src/Api
///   --context SagaModuleDbContext
///   -o Saga/Migrations
/// </summary>
internal sealed class SagaModuleDbContextFactory : IDesignTimeDbContextFactory<SagaModuleDbContext>
{
    public SagaModuleDbContext CreateDbContext(string[] args)
    {
        var configuration = new ConfigurationBuilder()
            .AddEnvironmentVariables()
            .AddCommandLine(args)
            .Build();

        var connectionString = configuration.GetConnectionString("appdb")
            ?? "Host=localhost;Database=modular_monolith_dev;Username=postgres;Password=postgres";

        var optionsBuilder = new DbContextOptionsBuilder<SagaModuleDbContext>()
            .UseNpgsql(connectionString)
            .UseSnakeCaseNamingConvention();

        return new SagaModuleDbContext(optionsBuilder.Options);
    }
}
