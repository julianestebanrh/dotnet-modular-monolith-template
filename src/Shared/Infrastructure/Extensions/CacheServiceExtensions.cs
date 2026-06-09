using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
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

        return services;
    }
}
