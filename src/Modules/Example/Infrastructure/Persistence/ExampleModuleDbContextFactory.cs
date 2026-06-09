using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using ModularMonolith.Shared.Application.Ports;

namespace ModularMonolith.Modules.Example.Infrastructure.Persistence;

/// <summary>
/// Design-time factory for EF Core migrations.
/// Provides a no-op ICurrentUser so migrations can be generated without a running host.
/// </summary>
internal sealed class ExampleModuleDbContextFactory : IDesignTimeDbContextFactory<ExampleModuleDbContext>
{
    public ExampleModuleDbContext CreateDbContext(string[] args)
    {
        var optionsBuilder = new DbContextOptionsBuilder<ExampleModuleDbContext>()
            .UseNpgsql("Host=localhost;Database=modular_monolith_dev;Username=postgres;Password=postgres")
            .UseSnakeCaseNamingConvention();

        return new ExampleModuleDbContext(optionsBuilder.Options, new NoOpCurrentUser());
    }

    private sealed class NoOpCurrentUser : ICurrentUser
    {
        public Guid UserId => Guid.Empty;
        public string Email => string.Empty;
        public bool IsAuthenticated => false;
        public bool HasPermission(string permission) => false;
    }
}
