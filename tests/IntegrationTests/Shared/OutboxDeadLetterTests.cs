using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using ErrorOr;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using ModularMonolith.IntegrationTests.Infrastructure;
using ModularMonolith.Modules.Identity.Infrastructure.Auth;
using ModularMonolith.Modules.Identity.Infrastructure.Persistence;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Application.Ports;
using ModularMonolith.Shared.Domain;
using ModularMonolith.Shared.Infrastructure.Inbox;
using ModularMonolith.Shared.Infrastructure.Metrics;
using ModularMonolith.Shared.Infrastructure.Outbox;

namespace ModularMonolith.IntegrationTests.Shared;

/// <summary>Retry backoff, explicit dead-lettering and operator replay of Outbox messages.</summary>
[Collection("Integration")]
public sealed class OutboxDeadLetterTests(IntegrationTestFixture fixture)
{
    [Fact]
    public async Task Failure_SchedulesABackoff_AndTheMessageIsNotClaimedBeforeItIsDue()
    {
        await DrainAsync();
        var message = await AddMessageAsync(new ProbeEvent(Guid.NewGuid()));
        var scenario = new Scenario { FailuresRemaining = int.MaxValue, ProbeId = ProbeOf(message) };
        using var provider = JobProvider(scenario, new OutboxOptions { RetryBaseDelaySeconds = 60, MaxRetries = 5 });
        var job = provider.GetRequiredService<ProcessOutboxMessagesJob>();
        var before = DateTime.UtcNow;

        await job.Execute();
        await job.Execute();

        scenario.Calls.Should().Be(1, "the second pass runs before the backoff is due");
        var stored = await ReadAsync(message.Id);
        stored.RetryCount.Should().Be(1);
        stored.ProcessedOnUtc.Should().BeNull();
        stored.DeadLetteredOnUtc.Should().BeNull();
        stored.Error.Should().Be("1 of 1 handlers failed: InvalidOperationException (attempt 1/5)");
        stored.LockedUntilUtc.Should().BeOnOrAfter(before.AddSeconds(47)).And.BeOnOrBefore(DateTime.UtcNow.AddSeconds(73));

        // Leave nothing behind a live backoff: other tests drain the shared Outbox and would wait for it.
        await MarkDeadLetteredAsync(message.Id);
    }

    [Fact]
    public async Task ExhaustedRetries_DeadLetter_ThenReplay_DeliversWithAFreshBudget()
    {
        await DrainAsync();
        var message = await AddMessageAsync(new ProbeEvent(Guid.NewGuid()));
        var scenario = new Scenario { FailuresRemaining = 2, ProbeId = ProbeOf(message) };
        using var provider = JobProvider(scenario, new OutboxOptions { RetryBaseDelaySeconds = 0, MaxRetries = 2 });
        var job = provider.GetRequiredService<ProcessOutboxMessagesJob>();

        await job.Execute();
        await job.Execute();

        var deadLettered = await ReadAsync(message.Id);
        deadLettered.DeadLetteredOnUtc.Should().NotBeNull();
        deadLettered.ProcessedOnUtc.Should().NotBeNull();
        deadLettered.RetryCount.Should().Be(2);

        using (var scope = fixture.CreateScope())
        {
            var service = scope.ServiceProvider.GetRequiredService<IOutboxDeadLetterService>();
            (await service.ListAsync(200)).Should().Contain(m => m.Id == message.Id && m.Replayable && m.Context == "identity");
            (await service.ReplayAsync(message.Id)).IsError.Should().BeFalse();
            (await service.ReplayAsync(message.Id)).FirstError.Code.Should().Be("Outbox.NotDeadLettered");
        }

        var replayed = await ReadAsync(message.Id);
        replayed.ProcessedOnUtc.Should().BeNull();
        replayed.DeadLetteredOnUtc.Should().BeNull();
        replayed.RetryCount.Should().Be(0);
        replayed.Error.Should().StartWith("Replayed at ").And.Contain("(attempt 2/2)");

        await job.Execute();

        var delivered = await ReadAsync(message.Id);
        delivered.ProcessedOnUtc.Should().NotBeNull();
        delivered.DeadLetteredOnUtc.Should().BeNull();
        scenario.Calls.Should().Be(3);
    }

    [Fact]
    public async Task Replay_RejectsRedactedCredentialEvents_AndUnknownIds()
    {
        var message = await AddMessageAsync(new SecretProbeEvent("sensitive-token"));
        await MarkDeadLetteredAsync(message.Id);

        using var scope = fixture.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<IOutboxDeadLetterService>();

        (await service.ListAsync(200)).Should().Contain(m => m.Id == message.Id && !m.Replayable);
        (await service.ReplayAsync(message.Id)).FirstError.Code.Should().Be("Outbox.RedactedCredentials");
        (await service.ReplayAsync(Guid.NewGuid())).FirstError.Type.Should().Be(ErrorType.NotFound);
    }

    [Fact]
    public async Task AdminEndpoints_ListAndReplay_RequireTheOutboxPermission()
    {
        var message = await AddMessageAsync(new ProbeEvent(Guid.NewGuid()));
        await MarkDeadLetteredAsync(message.Id);
        var client = fixture.Factory.CreateClient();

        using var anonymous = await client.GetAsync("/api/v1/admin/outbox/dead-letters");
        anonymous.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        using var forbidden = Request(HttpMethod.Get, "/api/v1/admin/outbox/dead-letters", Token("users:manage"));
        (await client.SendAsync(forbidden)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        using var list = Request(HttpMethod.Get, "/api/v1/admin/outbox/dead-letters?take=200", Token("outbox:manage"));
        using var listResponse = await client.SendAsync(list);
        listResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await listResponse.Content.ReadFromJsonAsync<List<DeadLetterMessageDto>>();
        body.Should().Contain(m => m.Id == message.Id);

        using var replay = Request(HttpMethod.Post, $"/api/v1/admin/outbox/dead-letters/{message.Id}/replay", Token("outbox:manage"));
        (await client.SendAsync(replay)).StatusCode.Should().Be(HttpStatusCode.Accepted);

        using var again = Request(HttpMethod.Post, $"/api/v1/admin/outbox/dead-letters/{message.Id}/replay", Token("outbox:manage"));
        (await client.SendAsync(again)).StatusCode.Should().Be(HttpStatusCode.Conflict);

        (await ReadAsync(message.Id)).DeadLetteredOnUtc.Should().BeNull();
    }

    private static HttpRequestMessage Request(HttpMethod method, string uri, string token)
    {
        var request = new HttpRequestMessage(method, uri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return request;
    }

    private string Token(string permission)
    {
        using var scope = fixture.CreateScope();
        return scope.ServiceProvider.GetRequiredService<IJwtService>()
            .GenerateAccessToken(Guid.NewGuid(), $"ops-{Guid.NewGuid():N}@test.com", [permission], roles: ["Admin"]);
    }

    private static Guid ProbeOf(OutboxMessage message) =>
        System.Text.Json.JsonSerializer.Deserialize<ProbeEvent>(message.Content)!.ProbeId;

    private async Task<OutboxMessage> AddMessageAsync<TEvent>(TEvent @event) where TEvent : notnull
    {
        using var scope = fixture.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityModuleDbContext>();
        db.Enqueue(@event, DateTime.UtcNow);
        await db.SaveChangesAsync();
        var type = typeof(TEvent).GetCustomAttributes(typeof(EventTypeNameAttribute), false).Cast<EventTypeNameAttribute>().Single().Name;
        return await db.OutboxMessages.AsNoTracking()
            .Where(m => m.Type == type && m.ProcessedOnUtc == null)
            .OrderByDescending(m => m.OccurredOnUtc)
            .FirstAsync();
    }

    private async Task MarkDeadLetteredAsync(Guid id)
    {
        using var scope = fixture.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityModuleDbContext>();
        var message = await db.OutboxMessages.SingleAsync(m => m.Id == id);
        message.ProcessedOnUtc = DateTime.UtcNow;
        message.DeadLetteredOnUtc = DateTime.UtcNow;
        message.RetryCount = 3;
        message.Error = "1 of 1 handlers failed: InvalidOperationException (attempt 3/3)";
        await db.SaveChangesAsync();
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
                .OutboxMessages.AnyAsync(message => message.ProcessedOnUtc == null);
        }, timeout: TimeSpan.FromSeconds(10), interval: TimeSpan.FromMilliseconds(100));
    }

    private ServiceProvider JobProvider(Scenario scenario, OutboxOptions options)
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
        services.AddScoped<IEventHandler<ProbeEvent>, ProbeHandler>();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(Options.Create(options));
        services.AddMetrics();
        services.AddSingleton<ModularMonolithMetrics>();
        services.AddTransient<ProcessOutboxMessagesJob>();
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
    }

    private sealed class FixtureScope(IServiceScope scope) : IDisposable
    {
        public IServiceProvider Services => scope.ServiceProvider;
        public void Dispose() => scope.Dispose();
    }

    private sealed class Scenario
    {
        private int _calls;
        public int FailuresRemaining { get; set; }
        public Guid ProbeId { get; init; }
        public int Calls => _calls;
        public void Record() => Interlocked.Increment(ref _calls);
    }

    [EventTypeName("tests.outbox.dead-letter-probe")]
    public sealed record ProbeEvent(Guid ProbeId);

    [EventTypeName("tests.outbox.dead-letter-secret-probe")]
    public sealed record SecretProbeEvent([property: OutboxEncrypted] string Token);

    [InboxHandlerKey("tests.outbox.dead-letter-probe.handler")]
    private sealed class ProbeHandler(Scenario scenario) : IEventHandler<ProbeEvent>
    {
        public Task HandleAsync(ProbeEvent domainEvent, CancellationToken ct)
        {
            // Other tests' probe messages share the table; only this scenario's message counts.
            if (domainEvent.ProbeId != scenario.ProbeId)
                return Task.CompletedTask;
            scenario.Record();
            if (scenario.FailuresRemaining-- > 0)
                throw new InvalidOperationException("probe failure");
            return Task.CompletedTask;
        }
    }
}
