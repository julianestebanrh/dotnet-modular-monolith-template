using ModularMonolith.Shared.Infrastructure.Extensions;

namespace ModularMonolith.Api.Infrastructure;

internal static class SharedInfrastructureExtensions
{
    /// <summary>
    /// Registers all cross-cutting shared infrastructure:
    /// - Redis cache (Singleton ICacheService)
    /// - Outbox interceptor + Hangfire job transients
    /// - SharedAuditDbContext + IAuditLogService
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
#if (Saga)
        services.AddSagaInfrastructure(configuration);
#endif
        return services;
    }
}
