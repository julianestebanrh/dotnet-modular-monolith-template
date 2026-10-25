using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ModularMonolith.Modules.Certificates.Infrastructure.Persistence;
using ModularMonolith.Shared.Application.Extensions;
using ModularMonolith.Shared.Infrastructure.Outbox;

namespace ModularMonolith.Modules.Certificates;

public static class CertificatesModule
{
    public static IServiceCollection AddCertificatesModule(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddDbContext<CertificatesModuleDbContext>((sp, options) =>
        {
            options.UseNpgsql(configuration.GetConnectionString("appdb"), npgsql => npgsql.EnableRetryOnFailure())
                .UseSnakeCaseNamingConvention();
            options.AddInterceptors(sp.GetRequiredService<ConvertDomainEventsToOutboxMessagesInterceptor>());
        });
        services.AddScoped<IOutboxContext>(sp => sp.GetRequiredService<CertificatesModuleDbContext>());
        services.AddEndpoints(typeof(CertificatesModule).Assembly);
        return services;
    }
}
