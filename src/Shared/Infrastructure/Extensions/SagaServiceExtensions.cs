using Hangfire;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ModularMonolith.Shared.Infrastructure.Saga;

namespace ModularMonolith.Shared.Infrastructure.Extensions;

public static class SagaServiceExtensions
{
    /// <summary>
    /// Registers SagaModuleDbContext, ISagaService, and the two Hangfire saga jobs.
    /// SagaModuleDbContext does NOT register as IOutboxContext — saga dispatch is isolated
    /// to ProcessSagaOutboxJob only (SC-08).
    /// ISagaDefinition implementations are registered per-module via Scrutor.
    /// </summary>
    public static IServiceCollection AddSagaInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddDbContext<SagaModuleDbContext>(options =>
            options.UseNpgsql(configuration.GetConnectionString("appdb"))
                   .UseSnakeCaseNamingConvention());

        services.AddScoped<ISagaService, SagaService>();
        services.AddTransient<ProcessSagaOutboxJob>();
        services.AddTransient<SagaTimeoutJob>();

        return services;
    }

    /// <summary>
    /// Registers Hangfire recurring jobs for the saga infrastructure.
    /// Must be called after Hangfire's JobStorage is initialized (from ApplicationStarted event).
    /// </summary>
    public static void RegisterSagaRecurringJobs()
    {
        RecurringJob.AddOrUpdate<ProcessSagaOutboxJob>(
            recurringJobId: "process-saga-outbox",
            methodCall: job => job.Execute(),
            cronExpression: "*/30 * * * * *");

        RecurringJob.AddOrUpdate<SagaTimeoutJob>(
            recurringJobId: "saga-timeouts",
            methodCall: job => job.Execute(),
            cronExpression: "*/60 * * * * *");
    }
}
