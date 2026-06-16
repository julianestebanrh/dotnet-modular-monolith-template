using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.Configuration;

namespace ModularMonolith.Modules.Notifications.Infrastructure.Persistence;

/// <summary>
/// Design-time factory for EF Core migrations (dotnet ef migrations add).
/// Used to generate the notifications schema migration without a running host.
/// </summary>
internal sealed class NotificationsModuleDbContextFactory : IDesignTimeDbContextFactory<NotificationsModuleDbContext>
{
    public NotificationsModuleDbContext CreateDbContext(string[] args)
    {
        var configuration = new ConfigurationBuilder()
            .AddEnvironmentVariables()
            .AddCommandLine(args)
            .Build();

        var connectionString = configuration.GetConnectionString("appdb")
            ?? "Host=localhost;Database=modular_monolith_dev;Username=postgres;Password=postgres";

        var optionsBuilder = new DbContextOptionsBuilder<NotificationsModuleDbContext>()
            .UseNpgsql(connectionString)
            .UseSnakeCaseNamingConvention();

        return new NotificationsModuleDbContext(optionsBuilder.Options);
    }
}
