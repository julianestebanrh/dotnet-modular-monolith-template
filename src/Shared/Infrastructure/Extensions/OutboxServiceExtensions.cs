using Hangfire;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ModularMonolith.Shared.Infrastructure.Inbox;
using ModularMonolith.Shared.Infrastructure.Metrics;
using ModularMonolith.Shared.Infrastructure.Outbox;

namespace ModularMonolith.Shared.Infrastructure.Extensions;

public static class OutboxServiceExtensions
{
    public static IServiceCollection AddOutboxProcessor(this IServiceCollection services)
    {
        services.AddDataProtection();
        services.AddOptions<OutboxOptions>().BindConfiguration("Outbox");
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<OutboxPayloadProtector>();
        services.AddMetrics();
        services.TryAddSingleton<ModularMonolithMetrics>();
        services.AddSingleton<ConvertDomainEventsToOutboxMessagesInterceptor>();
        services.AddTransient<ProcessOutboxMessagesJob>();
        services.AddTransient<CleanupOutboxMessagesJob>();
        services.AddTransient<CleanupInboxMessagesJob>();
        return services;
    }

    public static void RegisterOutboxRecurringJobs()
    {
        RecurringJob.AddOrUpdate<ProcessOutboxMessagesJob>(
            recurringJobId: "process-outbox-messages",
            methodCall: job => job.Execute(CancellationToken.None),
            cronExpression: "*/10 * * * * *");

        RecurringJob.AddOrUpdate<CleanupOutboxMessagesJob>(
            recurringJobId: "cleanup-outbox-messages",
            methodCall: job => job.Execute(),
            cronExpression: Cron.Weekly());

        RecurringJob.AddOrUpdate<CleanupInboxMessagesJob>(
            recurringJobId: "cleanup-inbox-messages",
            methodCall: job => job.Execute(),
            cronExpression: Cron.Weekly());
    }
}
