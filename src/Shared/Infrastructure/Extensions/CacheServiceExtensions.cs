using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using ModularMonolith.Shared.Application.Ports;
using ModularMonolith.Shared.Infrastructure.Caching;

namespace ModularMonolith.Shared.Infrastructure.Extensions;

public static class CacheServiceExtensions
{
    public static IServiceCollection AddCacheInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddStackExchangeRedisCache(options =>
            options.Configuration = configuration.GetConnectionString("redis"));

        services.AddSingleton<ICacheService, RedisCacheService>();
        services.TryAddSingleton(TimeProvider.System);
        services.AddKeyedSingleton<ICacheService>(CacheServiceKeys.BestEffort, (sp, _) =>
            new BestEffortCacheService(sp.GetRequiredService<ICacheService>(),
                sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<ILogger<BestEffortCacheService>>()));

        return services;
    }
}
