using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModularMonolith.IntegrationTests.Infrastructure;
using ModularMonolith.Modules.Identity.Infrastructure.Persistence;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Domain;
using ModularMonolith.Shared.Infrastructure.Inbox;
using ModularMonolith.Shared.Infrastructure.Metrics;
using ModularMonolith.Shared.Infrastructure.Outbox;

namespace ModularMonolith.IntegrationTests.Shared;

/// <summary>
/// The trace that saved an Outbox message continues when the message is processed: the message span is a child of
/// the producing span and each handler runs in a child of the message span, so asynchronous work shares the trace.
/// </summary>
[Collection("Integration")]
public sealed class OutboxTracingTests(IntegrationTestFixture fixture) : IDisposable
{
    private const string HandlerKey = "tests.tracing.handler";
    private readonly ConcurrentBag<Activity> _stopped = [];
    private readonly ActivityListener _listener = new()
    {
        ShouldListenTo = source => source.Name == OutboxTelemetry.ActivitySourceName,
        Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
    };

    private void Listen()
    {
        _listener.ActivityStopped = _stopped.Add;
        ActivitySource.AddActivityListener(_listener);
    }

    public void Dispose() => _listener.Dispose();

    [Fact]
    public async Task SavingInsideATrace_StoresItsTraceParent_AndOutsideATrace_StoresNone()
    {
        Guid traced;
        string producerId;
        using (var producer = new Activity("tests.producer").SetIdFormat(ActivityIdFormat.W3C).Start())
        {
            producerId = producer.Id!;
            traced = await EnqueueAsync();
        }

        var untraced = await EnqueueAsync();

        (await ReadAsync(traced)).TraceParent.Should().Be(producerId);
        (await ReadAsync(untraced)).TraceParent.Should().BeNull();
    }

    [Fact]
    public async Task Processing_ContinuesTheProducerTrace_ThroughEveryHandler()
    {
        await DrainAsync();
        Listen();
        ActivityTraceId traceId;
        ActivitySpanId producerSpan;
        Guid id;
        using (var producer = new Activity("tests.producer").SetIdFormat(ActivityIdFormat.W3C).Start())
        {
            traceId = producer.TraceId;
            producerSpan = producer.SpanId;
            id = await EnqueueAsync();
        }
        var scenario = new Scenario();
        using var provider = JobProvider(scenario);

        await provider.GetRequiredService<ProcessOutboxMessagesJob>().Execute();

        var process = ProcessSpan(id);
        process.TraceId.Should().Be(traceId);
        process.ParentSpanId.Should().Be(producerSpan);
        process.Kind.Should().Be(ActivityKind.Consumer);
        process.Status.Should().Be(ActivityStatusCode.Ok);
        process.GetTagItem("outbox.outcome").Should().Be("processed");

        var handler = _stopped.Single(activity => activity.ParentSpanId == process.SpanId);
        handler.GetTagItem("outbox.handler").Should().Be(HandlerKey);
        scenario.ObservedTraceIds.Should().Equal(traceId);
    }

    [Fact]
    public async Task FailedHandler_MarksTheSpansAsErrors_WithoutExceptionText()
    {
        await DrainAsync();
        Listen();
        Guid id;
        using (new Activity("tests.producer").SetIdFormat(ActivityIdFormat.W3C).Start())
            id = await EnqueueAsync();
        using var provider = JobProvider(new Scenario { Fail = true });

        await provider.GetRequiredService<ProcessOutboxMessagesJob>().Execute();

        var process = ProcessSpan(id);
        process.Status.Should().Be(ActivityStatusCode.Error);
        process.GetTagItem("outbox.outcome").Should().Be("retry_scheduled");
        var handler = _stopped.Single(activity => activity.ParentSpanId == process.SpanId);
        handler.Status.Should().Be(ActivityStatusCode.Error);
        handler.StatusDescription.Should().Be(nameof(InvalidOperationException));
    }

    [Fact]
    public async Task MessageWithoutTraceParent_StartsANewTrace()
    {
        await DrainAsync();
        Listen();
        var id = await EnqueueAsync();
        using var provider = JobProvider(new Scenario());

        await provider.GetRequiredService<ProcessOutboxMessagesJob>().Execute();

        var process = ProcessSpan(id);
        process.ParentSpanId.Should().Be(default(ActivitySpanId));
        process.Status.Should().Be(ActivityStatusCode.Ok);
    }

    private Activity ProcessSpan(Guid id) =>
        _stopped.Single(activity => (string?)activity.GetTagItem("messaging.message.id") == id.ToString());

    private async Task<Guid> EnqueueAsync()
    {
        using var scope = fixture.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityModuleDbContext>();
        var message = OutboxMessage.Create(new TracedEvent(Guid.NewGuid()), DateTime.UtcNow);
        db.OutboxMessages.Add(message);
        await db.SaveChangesAsync();
        return message.Id;
    }

    private async Task<OutboxMessage> ReadAsync(Guid id)
    {
        using var scope = fixture.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IdentityModuleDbContext>()
            .OutboxMessages.AsNoTracking().SingleAsync(message => message.Id == id);
    }

    private async Task DrainAsync()
    {
        await PollHelper.WaitUntilAsync(async () =>
        {
            using var scope = fixture.CreateScope();
            await scope.ServiceProvider.GetRequiredService<ProcessOutboxMessagesJob>().Execute();
            return !await scope.ServiceProvider.GetRequiredService<IdentityModuleDbContext>()
                .OutboxMessages.AnyAsync(message => message.ProcessedOnUtc == null && message.LockedUntilUtc == null);
        }, timeout: TimeSpan.FromSeconds(10), interval: TimeSpan.FromMilliseconds(100));
    }

    private ServiceProvider JobProvider(Scenario scenario)
    {
        using var scope = fixture.CreateScope();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(scenario);
        services.AddScoped(_ => new FixtureScope(fixture.CreateScope()));
        services.AddScoped(sp => sp.GetRequiredService<FixtureScope>().Services.GetRequiredService<IdentityModuleDbContext>());
        services.AddScoped<IOutboxContext>(sp => sp.GetRequiredService<IdentityModuleDbContext>());
        services.AddScoped(sp => sp.GetRequiredService<FixtureScope>().Services.GetRequiredService<IInboxService>());
        services.AddSingleton(new OutboxPayloadProtector(scope.ServiceProvider.GetRequiredService<IDataProtectionProvider>()));
        services.AddScoped<IEventHandler<TracedEvent>, TracedHandler>();
        services.AddSingleton(TimeProvider.System);
        services.AddMetrics();
        services.AddSingleton<ModularMonolithMetrics>();
        services.AddSingleton(Microsoft.Extensions.Options.Options.Create(new OutboxOptions { RetryBaseDelaySeconds = 0, MaxRetries = 3 }));
        services.AddTransient<ProcessOutboxMessagesJob>();
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
    }

    private sealed class FixtureScope(IServiceScope scope) : IDisposable
    {
        public IServiceProvider Services => scope.ServiceProvider;
        public void Dispose() => scope.Dispose();
    }

    [EventTypeName("tests.outbox.tracing")]
    public sealed record TracedEvent(Guid Value);

    private sealed class Scenario
    {
        public bool Fail { get; init; }
        public List<ActivityTraceId> ObservedTraceIds { get; } = [];
    }

    [InboxHandlerKey(HandlerKey)]
    private sealed class TracedHandler(Scenario scenario) : IEventHandler<TracedEvent>
    {
        public Task HandleAsync(TracedEvent domainEvent, CancellationToken ct)
        {
            scenario.ObservedTraceIds.Add(Activity.Current!.TraceId);
            return scenario.Fail
                ? throw new InvalidOperationException($"secret-detail {domainEvent.Value}")
                : Task.CompletedTask;
        }
    }
}
