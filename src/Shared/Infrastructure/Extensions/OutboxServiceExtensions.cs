using Hangfire;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ModularMonolith.Shared.Application.Ports;
using ModularMonolith.Shared.Infrastructure.Inbox;
using ModularMonolith.Shared.Infrastructure.Metrics;
using ModularMonolith.Shared.Infrastructure.Outbox;

namespace ModularMonolith.Shared.Infrastructure.Extensions;

public static class OutboxServiceExtensions
{
    public static IServiceCollection AddOutboxProcessor(this IServiceCollection services)
    {
        services.AddDataProtection();
        services.AddOptions<OutboxOptions>()
            .BindConfiguration("Outbox")
            .Validate(o => o.BatchSize is >= 1 and <= 1000, "Outbox:BatchSize must be between 1 and 1000.")
            .Validate(o => o.MaxRetries is >= 1 and <= 100, "Outbox:MaxRetries must be between 1 and 100.")
            .Validate(o => o.RetryBaseDelaySeconds >= 0, "Outbox:RetryBaseDelaySeconds must not be negative.")
            .Validate(o => o.RetryMaxDelaySeconds >= o.RetryBaseDelaySeconds,
                "Outbox:RetryMaxDelaySeconds must be at least Outbox:RetryBaseDelaySeconds.")
            .Validate(o => o.DeadLetterRetentionDays >= 1, "Outbox:DeadLetterRetentionDays must be at least 1.")
            .ValidateOnStart();
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<OutboxPayloadProtector>();
        services.AddMetrics();
        services.TryAddSingleton<ModularMonolithMetrics>();
        services.AddSingleton<ConvertDomainEventsToOutboxMessagesInterceptor>();
        services.AddTransient<ProcessOutboxMessagesJob>();
        services.AddTransient<CleanupOutboxMessagesJob>();
        services.AddTransient<CleanupInboxMessagesJob>();
        services.AddScoped<IOutboxDeadLetterService, OutboxDeadLetterService>();
        return services;
    }

    /// <summary>
    /// Registers through the host's own <see cref="IRecurringJobManager">: the static <c>RecurringJob</c> API writes to the
    /// process-wide <c>JobStorage.Current</c>, which another host built in the same process can repoint.
    /// </summary>
    public static void RegisterOutboxRecurringJobs(IRecurringJobManager manager)
    {
        manager.AddOrUpdate<ProcessOutboxMessagesJob>(
            recurringJobId: "process-outbox-messages",
            methodCall: job => job.Execute(CancellationToken.None),
            cronExpression: "*/10 * * * * *");

        manager.AddOrUpdate<CleanupOutboxMessagesJob>(
            recurringJobId: "cleanup-outbox-messages",
            methodCall: job => job.Execute(),
            cronExpression: Cron.Weekly());

        manager.AddOrUpdate<CleanupInboxMessagesJob>(
            recurringJobId: "cleanup-inbox-messages",
            methodCall: job => job.Execute(),
            cronExpression: Cron.Weekly());
    }
}
