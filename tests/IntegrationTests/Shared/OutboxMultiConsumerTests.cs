using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModularMonolith.IntegrationTests.Infrastructure;
using ModularMonolith.Modules.Identity.Infrastructure.Persistence;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Domain;
using ModularMonolith.Shared.Infrastructure.Auditing;
using ModularMonolith.Shared.Infrastructure.Inbox;
using ModularMonolith.Shared.Infrastructure.Metrics;
using ModularMonolith.Shared.Infrastructure.Outbox;

namespace ModularMonolith.IntegrationTests.Shared;

[Collection("Integration")]
public sealed class OutboxMultiConsumerTests(IntegrationTestFixture fixture)
{
    private const string FirstKey = "tests.multi.Z";
    private const string LastKey = "tests.multi.a";

    [Fact]
    public async Task AllHandlers_RunInOrdinalKeyOrder_AndHaveIndependentInboxRows()
    {
        await DrainAsync();
        var message = await AddMessageAsync();
        var scenario = new Scenario();
        // Deliberately reverse ordinal order (and use keys whose culture ordering differs).
        using var provider = JobProvider(scenario, typeof(LastHandler), typeof(FirstHandler));

        await provider.GetRequiredService<ProcessOutboxMessagesJob>().Execute();

        scenario.Calls.Select(call => call.Key).Should().Equal(FirstKey, LastKey);
        scenario.Received.Should().OnlyContain(evt => evt.Token == "sensitive-token");
        scenario.Calls.Select(call => call.ContextId).Should().OnlyHaveUniqueItems();
        await AssertInboxAsync(message.Id, FirstKey, LastKey);
        var stored = await ReadAsync(message.Id);
        stored.ProcessedOnUtc.Should().NotBeNull();
        stored.RetryCount.Should().Be(0);
        stored.Error.Should().BeNull();
        JsonSerializer.Deserialize<FanoutEvent>(stored.Content)!.Token.Should().Be("[redacted]");
    }

    [Fact]
    public async Task PartialFailure_RetriesOnlyFailedHandler_AndCountsOneAttempt()
    {
        await DrainAsync();
        var message = await AddMessageAsync();
        var scenario = new Scenario();
        scenario.FailuresRemaining[FirstKey] = 1;
        using var provider = JobProvider(scenario, typeof(FirstHandler), typeof(LastHandler));
        var job = provider.GetRequiredService<ProcessOutboxMessagesJob>();

        await job.Execute();

        var stored = await ReadAsync(message.Id);
        stored.ProcessedOnUtc.Should().BeNull();
        stored.RetryCount.Should().Be(1);
        stored.Error.Should().Be("1 of 2 handlers failed: InvalidOperationException (attempt 1/3)");
        scenario.Calls.Select(call => call.Key).Should().Equal(FirstKey, LastKey);
        await AssertInboxAsync(message.Id, LastKey);

        await job.Execute();

        stored = await ReadAsync(message.Id);
        stored.ProcessedOnUtc.Should().NotBeNull();
        stored.RetryCount.Should().Be(1);
        // Preserve the previous single-consumer behavior: successful retries retain the last error.
        stored.Error.Should().Be("1 of 2 handlers failed: InvalidOperationException (attempt 1/3)");
        scenario.Calls.Select(call => call.Key).Should().Equal(FirstKey, LastKey, FirstKey);
        await AssertInboxAsync(message.Id, FirstKey, LastKey);
    }

    [Fact]
    public async Task PermanentFailure_DeadLettersOnThirdPass_AndRedactsOnlyThen()
    {
        await DrainAsync();
        var message = await AddMessageAsync();
        var encryptedContent = (await ReadAsync(message.Id)).Content;
        encryptedContent.Should().Contain("enc:v1:").And.NotContain("sensitive-token");
        var scenario = new Scenario();
        scenario.FailuresRemaining[FirstKey] = int.MaxValue;
        using var provider = JobProvider(scenario, typeof(FirstHandler), typeof(LastHandler));
        var job = provider.GetRequiredService<ProcessOutboxMessagesJob>();

        for (var attempt = 1; attempt <= 3; attempt++)
        {
            await job.Execute();
            var stored = await ReadAsync(message.Id);
            stored.RetryCount.Should().Be(attempt);
            stored.Error.Should().Be($"1 of 2 handlers failed: InvalidOperationException (attempt {attempt}/3)");
            if (attempt < 3)
            {
                stored.ProcessedOnUtc.Should().BeNull();
                stored.Content.Should().Be(encryptedContent);
            }
            else
            {
                stored.ProcessedOnUtc.Should().NotBeNull();
                JsonSerializer.Deserialize<FanoutEvent>(stored.Content)!.Token.Should().Be("[redacted]");
                stored.Content.Should().NotContain("enc:v1:").And.NotContain("sensitive-token");
            }
            await AssertInboxAsync(message.Id, LastKey);
        }

        await job.Execute();
        (await ReadAsync(message.Id)).RetryCount.Should().Be(3);
        scenario.Calls.Count(call => call.Key == FirstKey).Should().Be(3);
        scenario.Calls.Count(call => call.Key == LastKey).Should().Be(1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MultipleFailures_CountOneAttempt_AndStoreOnlyDistinctExceptionTypes(bool sameExceptionType)
    {
        await DrainAsync();
        var message = await AddMessageAsync();
        var scenario = new Scenario();
        scenario.FailuresRemaining[FirstKey] = 1;
        scenario.FailuresRemaining[LastKey] = 1;
        if (!sameExceptionType)
            scenario.ArgumentFailures.Add(LastKey);
        using var provider = JobProvider(scenario, typeof(FirstHandler), typeof(LastHandler));

        await provider.GetRequiredService<ProcessOutboxMessagesJob>().Execute();

        var stored = await ReadAsync(message.Id);
        stored.RetryCount.Should().Be(1);
        stored.ProcessedOnUtc.Should().BeNull();
        var types = sameExceptionType ? "InvalidOperationException" : "InvalidOperationException, ArgumentException";
        stored.Error.Should().Be($"2 of 2 handlers failed: {types} (attempt 1/3)");
        stored.Error.Should().NotContain("sensitive-token").And.NotContain("private-payload");
        scenario.Calls.Select(call => call.Key).Should().Equal(FirstKey, LastKey);
        await AssertInboxAsync(message.Id);
    }

    [Fact]
    public async Task DuplicateKeys_RejectBeforeAnyHandler_AndUseNormalRetryLimit()
    {
        await DrainAsync();
        var message = await AddMessageAsync();
        var encryptedContent = (await ReadAsync(message.Id)).Content;
        var scenario = new Scenario();
        using var provider = JobProvider(scenario, typeof(LastHandler), typeof(DuplicateHandler));
        var job = provider.GetRequiredService<ProcessOutboxMessagesJob>();

        for (var attempt = 1; attempt <= 3; attempt++)
        {
            await job.Execute();
            var stored = await ReadAsync(message.Id);
            stored.RetryCount.Should().Be(attempt);
            stored.Error.Should().Be($"Duplicate handler keys (attempt {attempt}/3)");
            if (attempt < 3)
            {
                stored.ProcessedOnUtc.Should().BeNull();
                stored.Content.Should().Be(encryptedContent);
            }
            else
            {
                stored.ProcessedOnUtc.Should().NotBeNull();
                JsonSerializer.Deserialize<FanoutEvent>(stored.Content)!.Token.Should().Be("[redacted]");
            }
            scenario.Calls.Should().BeEmpty();
            await AssertInboxAsync(message.Id);
        }
    }

    [Fact]
    public async Task NoHandlers_MarksProcessedAndRedactsWithoutRetry()
    {
        await DrainAsync();
        var message = await AddMessageAsync();
        using var provider = JobProvider(new Scenario());

        await provider.GetRequiredService<ProcessOutboxMessagesJob>().Execute();

        var stored = await ReadAsync(message.Id);
        stored.ProcessedOnUtc.Should().NotBeNull();
        stored.RetryCount.Should().Be(0);
        stored.Error.Should().BeNull();
        JsonSerializer.Deserialize<FanoutEvent>(stored.Content)!.Token.Should().Be("[redacted]");
        await AssertInboxAsync(message.Id);
    }

    [Fact]
    public async Task FailedHandler_TrackedChangesCannotLeakToNextHandlerOrJobSave()
    {
        await DrainAsync();
        var probe = await AddMessageAsync(processed: true);
        var message = await AddMessageAsync(probe.Id);
        var scenario = new Scenario();
        scenario.FailuresRemaining[FirstKey] = 1;
        using var provider = JobProvider(scenario, typeof(FirstHandler), typeof(LastHandler));

        await provider.GetRequiredService<ProcessOutboxMessagesJob>().Execute();

        scenario.Calls.Select(call => call.Key).Should().Equal(FirstKey, LastKey);
        scenario.Calls.Select(call => call.ContextId).Should().OnlyHaveUniqueItems();
        scenario.ObservedProbeError.Should().BeNull("the later handler has its own change tracker");
        (await ReadAsync(probe.Id)).Error.Should().BeNull("neither handler success nor the job save may persist failed work");
        (await ReadAsync(message.Id)).RetryCount.Should().Be(1);
        await AssertInboxAsync(message.Id, LastKey);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InvalidEnvelope_PreservesTerminalErrorWithoutDispatch(bool unknownType)
    {
        await DrainAsync();
        var message = new OutboxMessage
        {
            Id = Guid.NewGuid(),
            Type = unknownType ? "tests.unknown-event" : "tests.outbox.multi-consumer",
            Content = "null",
            OccurredOnUtc = DateTime.UtcNow
        };
        using (var scope = fixture.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IdentityModuleDbContext>();
            db.OutboxMessages.Add(message);
            await db.SaveChangesAsync();
        }
        var scenario = new Scenario();
        using var provider = JobProvider(scenario, typeof(FirstHandler));

        await provider.GetRequiredService<ProcessOutboxMessagesJob>().Execute();

        var stored = await ReadAsync(message.Id);
        stored.ProcessedOnUtc.Should().NotBeNull();
        stored.RetryCount.Should().Be(0);
        stored.Error.Should().Be(unknownType ? "Type not found: tests.unknown-event" : "Deserialization returned null");
        scenario.Calls.Should().BeEmpty();
        await AssertInboxAsync(message.Id);
    }

    [Fact]
    public async Task SecondProcessor_DoesNotDispatchAMessageAnotherProcessorIsStillHandling()
    {
        await DrainAsync();
        var message = await AddMessageAsync();
        var scenario = new Scenario { Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously) };
        using var first = JobProvider(scenario, typeof(FirstHandler));
        using var second = JobProvider(scenario, typeof(FirstHandler));

        var running = Task.Run(() => first.GetRequiredService<ProcessOutboxMessagesJob>().Execute());
        await scenario.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var secondRun = Task.Run(() => second.GetRequiredService<ProcessOutboxMessagesJob>().Execute());
        // Without a claim the second processor enters the handler and parks on the gate too; give it a moment to do so.
        await Task.WhenAny(secondRun, Task.Delay(TimeSpan.FromSeconds(3)));
        var dispatchedWhileBlocked = scenario.Calls.Count;
        scenario.Gate.SetResult();
        await Task.WhenAll(running, secondRun);

        dispatchedWhileBlocked.Should().Be(1, "a claimed message must not be handed to a second processor");
        scenario.Calls.Should().ContainSingle();
        (await ReadAsync(message.Id)).ProcessedOnUtc.Should().NotBeNull();
    }

    private async Task<OutboxMessage> AddMessageAsync(Guid? probeId = null, bool processed = false)
    {
        using var scope = fixture.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityModuleDbContext>();
        var message = OutboxMessage.Create(new FanoutEvent("private-payload", "sensitive-token", probeId), DateTime.UtcNow);
        if (processed)
            message.ProcessedOnUtc = DateTime.UtcNow;
        db.OutboxMessages.Add(message);
        await db.SaveChangesAsync();
        return message;
    }

    private async Task<OutboxMessage> ReadAsync(Guid id)
    {
        using var scope = fixture.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IdentityModuleDbContext>()
            .OutboxMessages.AsNoTracking().SingleAsync(message => message.Id == id);
    }

    private async Task AssertInboxAsync(Guid id, params string[] keys)
    {
        using var scope = fixture.CreateScope();
        var inbox = scope.ServiceProvider.GetRequiredService<IInboxService>();
        foreach (var key in new[] { FirstKey, LastKey })
            (await inbox.IsProcessedAsync(id, key)).Should().Be(keys.Contains(key));
        var rows = await scope.ServiceProvider.GetRequiredService<SharedAuditDbContext>()
            .InboxMessages.AsNoTracking().Where(row => row.MessageId == id).ToListAsync();
        rows.Select(row => row.HandlerType).Should().BeEquivalentTo(keys);
    }

    private ServiceProvider JobProvider(Scenario scenario, params Type[] handlers)
    {
        using var scope = fixture.CreateScope();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(scenario);
        // Each job/handler scope owns a real fixture scope, including independent EF contexts and Inbox.
        services.AddScoped(_ => new FixtureScope(fixture.CreateScope()));
        services.AddScoped(sp => sp.GetRequiredService<FixtureScope>().Services.GetRequiredService<IdentityModuleDbContext>());
        services.AddScoped<IOutboxContext>(sp => sp.GetRequiredService<IdentityModuleDbContext>());
        services.AddScoped(sp => sp.GetRequiredService<FixtureScope>().Services.GetRequiredService<IInboxService>());
        services.AddSingleton(new OutboxPayloadProtector(scope.ServiceProvider.GetRequiredService<IDataProtectionProvider>()));
        foreach (var handler in handlers)
            services.AddScoped(typeof(IEventHandler<FanoutEvent>), handler);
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
                .OutboxMessages.AnyAsync(message => message.ProcessedOnUtc == null);
        }, timeout: TimeSpan.FromSeconds(10), interval: TimeSpan.FromMilliseconds(100));
    }

    private sealed class FixtureScope(IServiceScope scope) : IDisposable
    {
        public IServiceProvider Services => scope.ServiceProvider;
        public void Dispose() => scope.Dispose();
    }

    [EventTypeName("tests.outbox.multi-consumer")]
    public sealed record FanoutEvent(string Payload, [property: OutboxEncrypted] string Token, Guid? ProbeId);

    private sealed class Scenario
    {
        public Dictionary<string, int> FailuresRemaining { get; } = [];
        public HashSet<string> ArgumentFailures { get; } = [];
        public List<(string Key, Guid ContextId)> Calls { get; } = [];
        public List<FanoutEvent> Received { get; } = [];
        public string? ObservedProbeError { get; private set; }
        public TaskCompletionSource? Gate { get; init; }
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task HandleAsync(string key, IdentityModuleDbContext db, FanoutEvent evt, CancellationToken ct)
        {
            ct.Should().Be(CancellationToken.None);
            Calls.Add((key, db.ContextId.InstanceId));
            Received.Add(evt);
            if (Gate is not null)
            {
                Started.TrySetResult();
                await Gate.Task;
            }
            if (evt.ProbeId is { } probeId)
            {
                var probe = await db.OutboxMessages.SingleAsync(row => row.Id == probeId, ct);
                if (key == FirstKey)
                    probe.Error = "failed-handler-tracked-change";
                else
                {
                    ObservedProbeError = probe.Error;
                    await db.SaveChangesAsync(ct);
                }
            }
            if (FailuresRemaining.GetValueOrDefault(key) > 0)
            {
                FailuresRemaining[key]--;
                if (ArgumentFailures.Contains(key))
                    throw new ArgumentException($"{evt.Payload}: {evt.Token}");
                throw new InvalidOperationException($"{evt.Payload}: {evt.Token}");
            }
        }
    }

    [InboxHandlerKey(FirstKey)]
    private sealed class FirstHandler(Scenario scenario, IdentityModuleDbContext db) : IEventHandler<FanoutEvent>
    {
        public Task HandleAsync(FanoutEvent domainEvent, CancellationToken ct) => scenario.HandleAsync(FirstKey, db, domainEvent, ct);
    }

    [InboxHandlerKey(LastKey)]
    private sealed class LastHandler(Scenario scenario, IdentityModuleDbContext db) : IEventHandler<FanoutEvent>
    {
        public Task HandleAsync(FanoutEvent domainEvent, CancellationToken ct) => scenario.HandleAsync(LastKey, db, domainEvent, ct);
    }

    // Deliberately invalid test-only registration; production architecture scans exclude this assembly.
    [InboxHandlerKey(LastKey)]
    private sealed class DuplicateHandler(Scenario scenario, IdentityModuleDbContext db) : IEventHandler<FanoutEvent>
    {
        public Task HandleAsync(FanoutEvent domainEvent, CancellationToken ct) => scenario.HandleAsync(LastKey, db, domainEvent, ct);
    }
}
