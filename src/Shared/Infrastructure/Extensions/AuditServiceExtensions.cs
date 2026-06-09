using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Infrastructure.Auditing;

namespace ModularMonolith.Shared.Infrastructure.Extensions;

public static class AuditServiceExtensions
{
    public static IServiceCollection AddAuditInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddDbContext<SharedAuditDbContext>(options =>
            options.UseNpgsql(configuration.GetConnectionString("appdb"))
                   .UseSnakeCaseNamingConvention());

        services.AddScoped<IAuditLogService, AuditLogService>();

        return services;
    }
}
