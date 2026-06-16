using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace ModularMonolith.Modules.Notifications.Infrastructure.Persistence;

/// <summary>
/// Design-time factory for EF Core migrations (dotnet ef migrations add).
/// Used to generate the notifications schema migration without a running host.
/// </summary>
internal sealed class NotificationsModuleDbContextFactory : IDesignTimeDbContextFactory<NotificationsModuleDbContext>
{
    public NotificationsModuleDbContext CreateDbContext(string[] args)
    {
        var optionsBuilder = new DbContextOptionsBuilder<NotificationsModuleDbContext>()
            .UseNpgsql("Host=localhost;Database=modular_monolith_dev;Username=postgres;Password=postgres")
            .UseSnakeCaseNamingConvention();

        return new NotificationsModuleDbContext(optionsBuilder.Options);
    }
}
