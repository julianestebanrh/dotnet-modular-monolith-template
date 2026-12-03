using Hangfire;
using Hangfire.Common;
using Hangfire.States;
using Hangfire.Storage;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using ModularMonolith.IntegrationTests.Infrastructure;
using ModularMonolith.Shared.Infrastructure.Outbox;

namespace ModularMonolith.IntegrationTests.Production;

[Collection("Integration")]
public sealed class TerminationBudgetTests(IntegrationTestFixture fixture)
{
    [Fact]
    public void RealHost_DefaultTimeouts_AreAligned()
    {
        AssertTimeouts(fixture.Factory.Services, 150, 180);
    }

    [Fact]
    public async Task RealHost_ConfigurationOverrides_ReachHostAndHangfireOptions()
    {
        await using var factory = fixture.Factory.WithWebHostBuilder(builder =>
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["TerminationBudget:HangfireShutdownSeconds"] = "160",
                ["TerminationBudget:HostShutdownSeconds"] = "200"
            })));

        AssertTimeouts(factory.Services, 160, 200);
    }

    [Fact]
    public void RecurringRegistration_UsesTokenSignature_AndOldStoredSignatureStillResolves()
    {
        var storage = fixture.Factory.Services.GetRequiredService<JobStorage>();
        using var connection = storage.GetConnection();
        var recurring = connection.GetRecurringJobs().Single(job => job.Id == "process-outbox-messages");
        recurring.Job.Method.GetParameters().Select(parameter => parameter.ParameterType).Should().Equal(typeof(CancellationToken));
        var oldJob = Job.FromExpression<ProcessOutboxMessagesJob>(job => job.Execute());
        InvocationData.SerializeJob(oldJob).DeserializeJob().Method.GetParameters().Should().BeEmpty();
    }

    [Fact]
    public async Task InstalledHangfire_InjectsShutdownToken_InsteadOfSerializedNone()
    {
        // Exercise the installed 1.8.x worker, not a mock of its argument substitution.
        var storage = fixture.Factory.Services.GetRequiredService<JobStorage>();
        var probe = new TokenProbe();
        var queue = $"shutdown-{Guid.NewGuid():N}";
        using var server = new BackgroundJobServer(new BackgroundJobServerOptions
        {
            Queues = [queue],
            WorkerCount = 1,
            ShutdownTimeout = TimeSpan.FromSeconds(10),
            Activator = new ProbeActivator(probe)
        }, storage);
        var client = new BackgroundJobClient(storage);
        client.Create(Job.FromExpression<TokenProbe>(job => job.Execute(CancellationToken.None)), new EnqueuedState(queue));
        await probe.Started.Task.WaitAsync(TimeSpan.FromSeconds(20));

        server.SendStop();
        await probe.Stopped.Task.WaitAsync(TimeSpan.FromSeconds(10));
        server.WaitForShutdown(TimeSpan.FromSeconds(10));

        probe.Token.CanBeCanceled.Should().BeTrue();
        probe.Token.IsCancellationRequested.Should().BeTrue();
    }

    private static void AssertTimeouts(IServiceProvider services, int hangfire, int host)
    {
        // Hangfire.AspNetCore does not read IOptions<BackgroundJobServerOptions>, so assert on the options
        // the running hosted server actually holds.
        var hosted = services.GetServices<IHostedService>()
            .Single(service => service.GetType().FullName == "Hangfire.BackgroundJobServerHostedService");
        var serverOptions = (BackgroundJobServerOptions)hosted.GetType()
            .GetField("_options", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .GetValue(hosted)!;
        serverOptions.ShutdownTimeout.Should().Be(TimeSpan.FromSeconds(hangfire));
        services.GetRequiredService<IOptions<HostOptions>>().Value.ShutdownTimeout.Should().Be(TimeSpan.FromSeconds(host));
    }

    public sealed class TokenProbe
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Stopped { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public CancellationToken Token { get; private set; }
        public async Task Execute(CancellationToken token)
        {
            Token = token;
            Started.SetResult();
            var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var registration = token.Register(() => cancelled.TrySetResult());
            await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(25), CancellationToken.None);
            Stopped.SetResult();
        }
    }

    private sealed class ProbeActivator(TokenProbe probe) : JobActivator
    {
        public override object ActivateJob(Type jobType) => probe;
    }
}
