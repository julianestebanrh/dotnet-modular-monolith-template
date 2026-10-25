using ModularMonolith.Shared.Infrastructure.Extensions;

namespace ModularMonolith.Api.Infrastructure;

internal static class SharedInfrastructureExtensions
{
    /// <summary>
    /// Registers all cross-cutting shared infrastructure:
    /// - Redis cache (Singleton ICacheService)
    /// - Outbox interceptor + Hangfire job transients
    /// - SharedAuditDbContext + IAuditLogService
    /// - Optional singleton IFileStorage when Storage:Provider is configured
    ///
    /// Recurring Hangfire jobs must be registered AFTER app.Build() via RegisterOutboxRecurringJobs().
    /// </summary>
    public static IServiceCollection AddSharedInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddSingleton(TimeProvider.System);
        services.AddCacheInfrastructure(configuration);
        services.AddOutboxProcessor();
        services.AddAuditInfrastructure(configuration);
        services.AddFileStorage(configuration);
        return services;
    }
}
