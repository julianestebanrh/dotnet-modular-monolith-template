using Hangfire;
using Microsoft.Extensions.Options;

namespace ModularMonolith.Api.Infrastructure;

/// <summary>Upper bounds, not mandatory waits. Platform grace must exceed the host budget.</summary>
internal sealed class TerminationBudgetOptions
{
    public int HangfireShutdownSeconds { get; init; } = 150;
    public int HostShutdownSeconds { get; init; } = 180;
}

internal static class TerminationBudgetExtensions
{
    public static IServiceCollection AddTerminationBudget(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<TerminationBudgetOptions>()
            .Bind(configuration.GetSection("TerminationBudget"))
            // One SMTP delivery is bounded by SmtpSettings:SendTimeoutSeconds (at most 120 s). Keep a baseline reserve
            // above it; adopters must separately budget all consumers of a message.
            .Validate(options => options.HangfireShutdownSeconds > 120,
                "TerminationBudget:HangfireShutdownSeconds must exceed the SMTP network timeout baseline of 120 seconds.")
            .Validate(options => options.HostShutdownSeconds > options.HangfireShutdownSeconds,
                "TerminationBudget:HostShutdownSeconds must exceed TerminationBudget:HangfireShutdownSeconds.")
            .ValidateOnStart();
        services.AddOptions<HostOptions>().Configure<IOptions<TerminationBudgetOptions>>((options, budget) =>
            options.ShutdownTimeout = TimeSpan.FromSeconds(budget.Value.HostShutdownSeconds));
        return services;
    }

    /// <summary>
    /// Passed to <c>AddHangfireServer</c>: Hangfire.AspNetCore builds its own options and never reads
    /// <c>IOptions&lt;BackgroundJobServerOptions&gt;</c>, so the budget has to be applied through this delegate.
    /// </summary>
    public static void ConfigureHangfireServer(IServiceProvider services, BackgroundJobServerOptions options) =>
        options.ShutdownTimeout = TimeSpan.FromSeconds(
            services.GetRequiredService<IOptions<TerminationBudgetOptions>>().Value.HangfireShutdownSeconds);
}
