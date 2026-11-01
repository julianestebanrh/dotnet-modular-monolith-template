using Hangfire;
using MailKit.Net.Smtp;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using ModularMonolith.Api.Infrastructure;

namespace ModularMonolith.UnitTests.Api;

public sealed class TerminationBudgetTests
{
    [Fact]
    public void Defaults_ReserveSmtpNetworkTimeout_ThenHangfire_ThenHost()
    {
        using var provider = Services().BuildServiceProvider();
        var budget = provider.GetRequiredService<IOptions<TerminationBudgetOptions>>().Value;
        using var smtp = new SmtpClient();
        smtp.Timeout.Should().Be(120_000, "the documented baseline must track the installed MailKit version");
        budget.HangfireShutdownSeconds.Should().Be(150).And.BeGreaterThan(smtp.Timeout / 1000);
        budget.HostShutdownSeconds.Should().Be(180).And.BeGreaterThan(budget.HangfireShutdownSeconds);
        provider.GetRequiredService<IOptions<HostOptions>>().Value.ShutdownTimeout.Should().Be(TimeSpan.FromSeconds(180));
        HangfireTimeout(provider).Should().Be(TimeSpan.FromSeconds(150));
    }

    [Theory]
    [InlineData(0, 180)]
    [InlineData(-1, 180)]
    [InlineData(120, 180)]
    [InlineData(150, 0)]
    [InlineData(150, -1)]
    [InlineData(150, 150)]
    [InlineData(180, 150)]
    public async Task InvalidBudgets_FailAtHostStartup(int hangfire, int host)
    {
        var start = async () =>
        {
            using var application = new HostBuilder().ConfigureServices(services =>
            {
                foreach (var descriptor in Services(hangfire, host)) services.Add(descriptor);
            }).Build();
            await application.StartAsync();
        };

        await start.Should().ThrowAsync<OptionsValidationException>();
    }

    [Fact]
    public void Overrides_AreAppliedToBothConsumers()
    {
        using var provider = Services(160, 200).BuildServiceProvider();
        provider.GetRequiredService<IOptions<HostOptions>>().Value.ShutdownTimeout.Should().Be(TimeSpan.FromSeconds(200));
        HangfireTimeout(provider).Should().Be(TimeSpan.FromSeconds(160));
    }

    private static TimeSpan HangfireTimeout(IServiceProvider provider)
    {
        var options = new BackgroundJobServerOptions();
        TerminationBudgetExtensions.ConfigureHangfireServer(provider, options);
        return options.ShutdownTimeout;
    }

    private static IServiceCollection Services(int? hangfire = null, int? host = null)
    {
        var values = new Dictionary<string, string?>();
        if (hangfire.HasValue) values["TerminationBudget:HangfireShutdownSeconds"] = hangfire.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (host.HasValue) values["TerminationBudget:HostShutdownSeconds"] = host.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return new ServiceCollection().AddTerminationBudget(new ConfigurationBuilder().AddInMemoryCollection(values).Build());
    }
}
