using System.Diagnostics.Metrics;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModularMonolith.IntegrationTests.Infrastructure;
using ModularMonolith.Modules.Identity.Infrastructure.Persistence;
#if (ExampleModule)
using ModularMonolith.Modules.Example.Infrastructure.Persistence;
#endif
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Domain;
using ModularMonolith.Shared.Infrastructure.Inbox;
using ModularMonolith.Shared.Infrastructure.Metrics;
using ModularMonolith.Shared.Infrastructure.Outbox;

namespace ModularMonolith.IntegrationTests.Shared;

[Collection("Integration")]
public sealed class OutboxShutdownTests(IntegrationTestFixture fixture)
{
    private const string HandlerKey = "tests.shutdown.handler";

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public async Task Shutdown_FinishesCurrentMessage_ReleasesRemainder_AndResumesWithoutDuplicates(int count)
    {
        await DrainAsync();
        var ids = await SeedAsync(count);
        using var shutdown = new CancellationTokenSource();
        var scenario = new Scenario(shutdown);
        using var provider = JobProvider(scenario);
        var job = provider.GetRequiredService<ProcessOutboxMessagesJob>();
        var processed = 0L;
        var retried = 0L;
        var failed = 0L;
        var pending = -1d;
        var lastPass = 0d;
        using var listener = new MeterListener
        {
            InstrumentPublished = (instrument, capture) =>
            {
                if (ReferenceEquals(instrument.Meter.Scope, provider.GetRequiredService<IMeterFactory>()))
                    capture.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((instrument, value, _, _) =>
        {
            if (instrument.Name == "modular_monolith.outbox.processed") processed += value;
            if (instrument.Name == "modular_monolith.outbox.retried") retried += value;
            if (instrument.Name == "modular_monolith.outbox.failed") failed += value;
        });
        listener.SetMeasurementEventCallback<double>((instrument, value, _, _) =>
        {
            if (instrument.Name == "modular_monolith.outbox.pending") pending = value;
            if (instrument.Name == "modular_monolith.outbox.last_pass_timestamp") lastPass = value;
        });
        listener.Start();

        await ExecuteAsync(job, shutdown.Token);

        scenario.Calls.Should().Equal(ids[0]);
        processed.Should().Be(1);
        retried.Should().Be(0);
        failed.Should().Be(0);
        listener.RecordObservableInstruments();
        pending.Should().Be(count - 1);
        lastPass.Should().BeGreaterThan(DateTimeOffset.UtcNow.AddMinutes(-1).ToUnixTimeSeconds());
        scenario.Logs.Should().HaveCount(count > 1 ? 1 : 0);
        if (count > 1)
            scenario.Logs[0].Should().Be($"Outbox pass stopped for shutdown with {count - 1} messages left; leases released");
        for (var i = 0; i < count; i++)
            await AssertStoredAsync(ids[i], processed: i == 0);

        await ExecuteAsync(job, CancellationToken.None);

        scenario.Calls.Should().Equal(ids);
        foreach (var id in ids)
            await AssertStoredAsync(id, processed: true);
    }

    [Fact]
    public async Task AlreadyCancelled_DoesNotClaimOrDispatch()
    {
        await DrainAsync();
        var ids = await SeedAsync(2);
        using var shutdown = new CancellationTokenSource();
        shutdown.Cancel();
        var scenario = new Scenario(shutdown);
        using var provider = JobProvider(scenario);

        await ExecuteAsync(provider.GetRequiredService<ProcessOutboxMessagesJob>(), shutdown.Token);

        scenario.Calls.Should().BeEmpty();
        foreach (var id in ids)
            await AssertStoredAsync(id, processed: false);
        // A live pass can claim every untouched message immediately.
        await ExecuteAsync(provider.GetRequiredService<ProcessOutboxMessagesJob>(), CancellationToken.None);
        scenario.Calls.Should().Equal(ids);
    }

#if (ExampleModule)
    [Fact]
    public async Task Shutdown_BetweenContexts_DoesNotClaimTheNextContext()
    {
        await DrainAsync();
        var identityIds = await SeedAsync(1);
        var exampleId = Guid.NewGuid();
        using (var scope = fixture.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ExampleModuleDbContext>();
            var message = OutboxMessage.Create(new ShutdownEvent(exampleId), DateTime.UtcNow);
            db.OutboxMessages.Add(message);
            await db.SaveChangesAsync();
        }
        using var shutdown = new CancellationTokenSource();
        var scenario = new Scenario(shutdown);
        using var provider = JobProvider(scenario, includeExample: true);
        var job = provider.GetRequiredService<ProcessOutboxMessagesJob>();

        await ExecuteAsync(job, shutdown.Token);

        scenario.Calls.Should().Equal(identityIds);
        using (var scope = fixture.CreateScope())
        {
            var content = JsonSerializer.Serialize(new ShutdownEvent(exampleId));
            var row = await scope.ServiceProvider.GetRequiredService<ExampleModuleDbContext>()
                .OutboxMessages.AsNoTracking().SingleAsync(row => row.Content == content);
            row.ProcessedOnUtc.Should().BeNull();
            row.LockedUntilUtc.Should().BeNull();
            row.RetryCount.Should().Be(0);
            row.Error.Should().BeNull();
        }
        await ExecuteAsync(job, CancellationToken.None);
        scenario.Calls.Should().Equal(identityIds[0], exampleId);
    }
#endif

    private static Task ExecuteAsync(ProcessOutboxMessagesJob job, CancellationToken token) => job.Execute(token);

    private async Task<Guid[]> SeedAsync(int count)
    {
        using var scope = fixture.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityModuleDbContext>();
        var ids = Enumerable.Range(0, count).Select(_ => Guid.NewGuid()).ToArray();
        for (var i = 0; i < count; i++)
        {
            var message = OutboxMessage.Create(new ShutdownEvent(ids[i]), DateTime.UtcNow.AddMinutes(-1).AddSeconds(i));
            db.OutboxMessages.Add(message);
        }
        await db.SaveChangesAsync();
        return ids;
    }

    private async Task AssertStoredAsync(Guid id, bool processed)
    {
        using var scope = fixture.CreateScope();
        var content = JsonSerializer.Serialize(new ShutdownEvent(id));
        var row = await scope.ServiceProvider.GetRequiredService<IdentityModuleDbContext>()
            .OutboxMessages.AsNoTracking().SingleAsync(row => row.Content == content);
        row.ProcessedOnUtc.HasValue.Should().Be(processed);
        row.LockedUntilUtc.Should().BeNull();
        row.RetryCount.Should().Be(0);
        row.Error.Should().BeNull();
        (await scope.ServiceProvider.GetRequiredService<IInboxService>().IsProcessedAsync(row.Id, HandlerKey)).Should().Be(processed);
    }

    private ServiceProvider JobProvider(Scenario scenario, bool includeExample = false)
    {
        using var scope = fixture.CreateScope();
        var services = new ServiceCollection();
        services.AddLogging(builder => builder.AddProvider(new ShutdownLogProvider(scenario)));
        services.AddSingleton(scenario);
        services.AddScoped(_ => new FixtureScope(fixture.CreateScope()));
        services.AddScoped<IOutboxContext>(sp => sp.GetRequiredService<FixtureScope>().Services.GetRequiredService<IdentityModuleDbContext>());
#if (ExampleModule)
        if (includeExample)
            services.AddScoped<IOutboxContext>(sp => sp.GetRequiredService<FixtureScope>().Services.GetRequiredService<ExampleModuleDbContext>());
#endif
        services.AddScoped(sp => sp.GetRequiredService<FixtureScope>().Services.GetRequiredService<IInboxService>());
        services.AddSingleton(new OutboxPayloadProtector(scope.ServiceProvider.GetRequiredService<IDataProtectionProvider>()));
        services.AddScoped<IEventHandler<ShutdownEvent>, ShutdownHandler>();
        services.AddSingleton(TimeProvider.System);
        services.AddMetrics();
        services.AddSingleton<ModularMonolithMetrics>();
        // Historical pass-by-pass policy: retry on the next pass, three attempts (see OutboxDeadLetterTests for backoff).
        services.AddSingleton(Microsoft.Extensions.Options.Options.Create(new OutboxOptions { RetryBaseDelaySeconds = 0, MaxRetries = 3 }));
        services.AddTransient<ProcessOutboxMessagesJob>();
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
    }

    private async Task DrainAsync()
    {
        await PollHelper.WaitUntilAsync(async () =>
        {
            using var scope = fixture.CreateScope();
            await scope.ServiceProvider.GetRequiredService<ProcessOutboxMessagesJob>().Execute();
            return !await scope.ServiceProvider.GetRequiredService<IdentityModuleDbContext>()
                .OutboxMessages.AnyAsync(row => row.ProcessedOnUtc == null);
        }, timeout: TimeSpan.FromSeconds(10), interval: TimeSpan.FromMilliseconds(100));
    }

    private sealed class FixtureScope(IServiceScope scope) : IDisposable
    {
        public IServiceProvider Services => scope.ServiceProvider;
        public void Dispose() => scope.Dispose();
    }

    [EventTypeName("tests.outbox.shutdown")]
    public sealed record ShutdownEvent(Guid Tag);

    private sealed class Scenario(CancellationTokenSource shutdown)
    {
        public List<Guid> Calls { get; } = [];
        public List<string> Logs { get; } = [];
        public void Handle(ShutdownEvent evt, CancellationToken ct)
        {
            ct.Should().Be(CancellationToken.None, "shutdown must not abort the in-flight handler");
            Calls.Add(evt.Tag);
            shutdown.Cancel();
        }
    }

    [InboxHandlerKey(HandlerKey)]
    private sealed class ShutdownHandler(Scenario scenario) : IEventHandler<ShutdownEvent>
    {
        public Task HandleAsync(ShutdownEvent domainEvent, CancellationToken ct)
        {
            scenario.Handle(domainEvent, ct);
            return Task.CompletedTask;
        }
    }

    private sealed class ShutdownLogProvider(Scenario scenario) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => new ShutdownLogger(scenario);
        public void Dispose() { }
    }

    private sealed class ShutdownLogger(Scenario scenario) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var text = formatter(state, exception);
            if (logLevel == LogLevel.Information && text.StartsWith("Outbox pass stopped", StringComparison.Ordinal))
                scenario.Logs.Add(text);
        }
    }
}
