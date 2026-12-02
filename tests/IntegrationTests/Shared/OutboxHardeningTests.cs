using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModularMonolith.IntegrationTests.Infrastructure;
using ModularMonolith.Modules.Identity.Infrastructure.Persistence;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Contracts.Events;
using ModularMonolith.Shared.Domain;
using ModularMonolith.Shared.Infrastructure.Inbox;
using ModularMonolith.Shared.Infrastructure.Metrics;
using ModularMonolith.Shared.Infrastructure.Outbox;

namespace ModularMonolith.IntegrationTests.Shared;

[Collection("Integration")]
public sealed class OutboxHardeningTests(IntegrationTestFixture fixture)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Failure_RetriesWithoutLeaking_ThenDeadLettersAndRedacts(bool decryptFailure)
    {
        await DrainAsync();
        using var scope = fixture.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityModuleDbContext>();
        var @event = NewEvent(decryptFailure ? "enc:v1:tampered-secret-value" : "sensitive-token");
        var message = OutboxMessage.Create(@event, DateTime.UtcNow);
        db.OutboxMessages.Add(message);
        await db.SaveChangesAsync();
        var storedContent = (await db.OutboxMessages.AsNoTracking().SingleAsync(row => row.Id == message.Id)).Content;
        storedContent.Should().Contain("enc:v1:");
        var handler = new RecordingHandler(fail: true);
        using var provider = JobProvider(db, scope.ServiceProvider, handler);
        var job = provider.GetRequiredService<ProcessOutboxMessagesJob>();

        for (var attempt = 1; attempt <= 3; attempt++)
        {
            await job.Execute();
            var stored = await db.OutboxMessages.AsNoTracking().SingleAsync(row => row.Id == message.Id);
            stored.RetryCount.Should().Be(attempt);
            stored.Error.Should().Be(decryptFailure
                ? $"CryptographicException (attempt {attempt}/3)"
                : $"1 of 1 handlers failed: InvalidOperationException (attempt {attempt}/3)");
            stored.Error.Should().NotContain(@event.Email).And.NotContain(@event.Token);
            if (attempt < 3)
            {
                stored.ProcessedOnUtc.Should().BeNull();
                stored.Content.Should().Be(storedContent, "credentials remain encrypted while retrying");
            }
            else
            {
                stored.ProcessedOnUtc.Should().NotBeNull();
                JsonSerializer.Deserialize<UserRegisteredEvent>(stored.Content)!.Token.Should().Be("[redacted]");
                stored.Content.Should().NotContain(@event.Token).And.NotContain("enc:v1:");
            }
        }
        handler.Calls.Should().Be(decryptFailure ? 0 : 3);
        await job.Execute();
        (await db.OutboxMessages.AsNoTracking().SingleAsync(row => row.Id == message.Id)).RetryCount.Should().Be(3);
        handler.Calls.Should().Be(decryptFailure ? 0 : 3);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LegacyPlaintextMessage_ProcessesAndRedacts_IncludingInboxHit(bool inboxHit)
    {
        await DrainAsync();
        using var scope = fixture.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityModuleDbContext>();
        var @event = NewEvent("legacy-token");
        var message = OutboxMessage.Create(@event, DateTime.UtcNow);
        // Simulate a row already written by an old deployment, bypassing the new write interceptor.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO identity.outbox_messages (id, type, content, occurred_on_utc, retry_count)
            VALUES ({message.Id}, {message.Type}, CAST({message.Content} AS jsonb), {message.OccurredOnUtc}, 0)
            """);
        var inbox = scope.ServiceProvider.GetRequiredService<IInboxService>();
        if (inboxHit)
            await inbox.MarkProcessedAsync(message.Id, "tests.outbox-hardening.handler", DateTime.UtcNow);
        var handler = new RecordingHandler(fail: false);
        using var provider = JobProvider(db, scope.ServiceProvider, handler);

        await provider.GetRequiredService<ProcessOutboxMessagesJob>().Execute();

        var stored = await db.OutboxMessages.AsNoTracking().SingleAsync(row => row.Id == message.Id);
        stored.ProcessedOnUtc.Should().NotBeNull();
        stored.RetryCount.Should().Be(0);
        stored.Error.Should().BeNull();
        var redacted = JsonSerializer.Deserialize<UserRegisteredEvent>(stored.Content)!;
        redacted.Should().Be(@event with { Token = "[redacted]" });
        handler.Calls.Should().Be(inboxHit ? 0 : 1);
        if (!inboxHit)
            handler.Received.Should().Be(@event);
        (await inbox.IsProcessedAsync(message.Id, "tests.outbox-hardening.handler")).Should().BeTrue();
    }

    private static UserRegisteredEvent NewEvent(string token) => new(
        Guid.NewGuid(), $"outbox_{Guid.NewGuid():N}@example.com", "Outbox user", token, "https://example.com");

    private static ServiceProvider JobProvider(IdentityModuleDbContext db, IServiceProvider services, RecordingHandler handler)
    {
        var collection = new ServiceCollection();
        collection.AddLogging();
        collection.AddSingleton<IOutboxContext>(db);
        collection.AddSingleton(services.GetRequiredService<IInboxService>());
        collection.AddSingleton(new OutboxPayloadProtector(services.GetRequiredService<IDataProtectionProvider>()));
        collection.AddSingleton<IEventHandler<UserRegisteredEvent>>(handler);
        collection.AddSingleton(TimeProvider.System);
        collection.AddMetrics();
        collection.AddSingleton<ModularMonolithMetrics>();
        // Historical pass-by-pass policy: retry on the next pass, three attempts (see OutboxDeadLetterTests for backoff).
        collection.AddSingleton(Microsoft.Extensions.Options.Options.Create(new OutboxOptions { RetryBaseDelaySeconds = 0, MaxRetries = 3 }));
        collection.AddTransient<ProcessOutboxMessagesJob>();
        return collection.BuildServiceProvider();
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

    [InboxHandlerKey("tests.outbox-hardening.handler")]
    private sealed class RecordingHandler(bool fail) : IEventHandler<UserRegisteredEvent>
    {
        public int Calls { get; private set; }
        public UserRegisteredEvent? Received { get; private set; }

        public Task HandleAsync(UserRegisteredEvent @event, CancellationToken cancellationToken = default)
        {
            Calls++;
            Received = @event;
            if (fail)
                throw new InvalidOperationException($"Handler failed for {@event.Email}: {@event.Token}");
            return Task.CompletedTask;
        }
    }
}
