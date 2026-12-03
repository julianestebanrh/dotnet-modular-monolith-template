using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ModularMonolith.Shared.Application.Ports;
using ModularMonolith.Shared.Infrastructure.Auditing;
using ModularMonolith.Shared.Infrastructure.Inbox;

namespace ModularMonolith.Shared.Infrastructure.Extensions;

public static class AuditServiceExtensions
{
    public static IServiceCollection AddAuditInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddDbContext<SharedAuditDbContext>(options =>
            options.UseNpgsql(
                       configuration.GetConnectionString("appdb"),
                       npgsql => npgsql.EnableRetryOnFailure())
                   .UseSnakeCaseNamingConvention());

        services.AddDataProtectionKeyRing(configuration);

        services.AddScoped<IAuditLogService, AuditLogService>();
        services.AddScoped<IInboxService, InboxService>();

        return services;
    }
}
