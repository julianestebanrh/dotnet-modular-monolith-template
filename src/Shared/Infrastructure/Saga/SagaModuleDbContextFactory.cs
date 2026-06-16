using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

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
        var optionsBuilder = new DbContextOptionsBuilder<SagaModuleDbContext>()
            .UseNpgsql("Host=localhost;Database=modular_monolith_dev;Username=postgres;Password=postgres")
            .UseSnakeCaseNamingConvention();

        return new SagaModuleDbContext(optionsBuilder.Options);
    }
}
