using System.Data.Common;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;
using Microsoft.Extensions.DependencyInjection;
using ModularMonolith.IntegrationTests.Infrastructure;
using ModularMonolith.Modules.Example.Infrastructure.Persistence;
using ModularMonolith.Modules.Example.Domain;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Application.Extensions;
using ModularMonolith.Shared.Application.Idempotency;
using ModularMonolith.Shared.Application.Ports;
using ModularMonolith.Shared.Contracts.Events;
using ModularMonolith.Shared.Infrastructure.Idempotency;
using ModularMonolith.Shared.Infrastructure.Outbox;
using ModularMonolith.Modules.Identity.Infrastructure.Auth;

namespace ModularMonolith.IntegrationTests.Example;

[Collection("Integration")]
public sealed class IdempotencyTests(IntegrationTestFixture fixture)
{
    [Fact]
    public async Task ConcurrentSameKey_CreatesOneItemAndOneBusinessOutboxEvent()
    {
        var caller = Caller();
        var key = Guid.NewGuid().ToString();
        var responses = await Task.WhenAll(Enumerable.Range(0, 8)
            .Select(_ => SendAsync(caller.Token, key, "Concurrent item")));
        var firstBody = await responses[0].Content.ReadAsStringAsync();
        foreach (var response in responses)
        {
            response.StatusCode.Should().Be(HttpStatusCode.Created);
            (await response.Content.ReadAsStringAsync()).Should().Be(firstBody);
            response.Headers.Location.Should().Be(responses[0].Headers.Location);
            response.Content.Headers.ContentType!.ToString().Should().Be("application/json; charset=utf-8");
        }
        await AssertEffectsAsync(caller, 1);
    }

    [Fact]
    public async Task SameKeyDifferentPayload_ReturnsConflictAndLeavesAllEffectsUnchanged()
    {
        var caller = Caller();
        var key = Guid.NewGuid().ToString();
        var created = await SendAsync(caller.Token, key, "Original");
        created.StatusCode.Should().Be(HttpStatusCode.Created);
        var before = await ListAsync(caller.Token);
        var response = await SendAsync(caller.Token, key, "Changed");
        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await response.Content.ReadAsStringAsync()).Should().Be(
            "{\"type\":\"https://errors.modularmonolith.dev/conflict\",\"title\":\"The Idempotency-Key was already used with a different request.\",\"status\":409}");
        (await ListAsync(caller.Token)).Should().Be(before);
        await AssertEffectsAsync(caller, 1);
        var replay = await SendAsync(caller.Token, key, "Original");
        (await replay.Content.ReadAsStringAsync()).Should().Be(await created.Content.ReadAsStringAsync());
        await AssertEffectsAsync(caller, 1);
    }

    [Fact]
    public async Task SameKeyDifferentCaller_IsIsolatedAndPreservesUserIsolation()
    {
        var first = Caller();
        var second = Caller();
        var key = Guid.NewGuid().ToString();
        var a = await SendAsync(first.Token, key, "First caller");
        var b = await SendAsync(second.Token, key, "Second caller");
        a.StatusCode.Should().Be(HttpStatusCode.Created);
        b.StatusCode.Should().Be(HttpStatusCode.Created);
        (await a.Content.ReadAsStringAsync()).Should().NotBe(await b.Content.ReadAsStringAsync());
        (await ListAsync(first.Token)).Should().Contain("First caller").And.NotContain("Second caller");
        (await ListAsync(second.Token)).Should().Contain("Second caller").And.NotContain("First caller");
        await AssertEffectsAsync(first, 1);
        await AssertEffectsAsync(second, 1);
    }

    [Fact]
    public async Task WithoutKey_PreservesIndependentCreatesAndPersistedAuditTimestamps()
    {
        var caller = Caller();
        var first = await SendAsync(caller.Token, null, "No key");
        var second = await SendAsync(caller.Token, null, "No key");
        first.StatusCode.Should().Be(HttpStatusCode.Created);
        second.StatusCode.Should().Be(HttpStatusCode.Created);
        (await first.Content.ReadAsStringAsync()).Should().NotBe(await second.Content.ReadAsStringAsync());
        first.Headers.Should().NotContainKey("Idempotent-Replayed");
        await AssertEffectsAsync(caller, 2);
        using var list = JsonDocument.Parse(await ListAsync(caller.Token));
        foreach (var item in list.RootElement.GetProperty("items").EnumerateArray())
            item.GetProperty("createdAt").GetDateTime().Should().NotBe(default);
    }

    [Theory]
    [InlineData("D")]
    [InlineData("N")]
    [InlineData("B")]
    [InlineData("P")]
    [InlineData("X")]
    public async Task ValidGuidFormats_ReplayTheSameCanonicalKey(string format)
    {
        var caller = Caller();
        var key = Guid.NewGuid();
        var first = await SendAsync(caller.Token, key.ToString(format), "GUID client");
        var replay = await SendAsync(caller.Token, key.ToString("D"), "GUID client");
        first.StatusCode.Should().Be(HttpStatusCode.Created);
        replay.StatusCode.Should().Be(HttpStatusCode.Created);
        (await replay.Content.ReadAsStringAsync()).Should().Be(await first.Content.ReadAsStringAsync());
        replay.Headers.GetValues("Idempotent-Replayed").Should().Equal("true");
        await AssertEffectsAsync(caller, 1);
    }

    [Theory]
    [InlineData("bad-key")]
    [InlineData("00000000-0000-0000-0000-00000000000000000000-0000-0000-0000-00000000000000000000-0000-0000-0000-00000000000000000000-0000-0000-0000-000000000000")]
    public async Task InvalidKey_RejectsWithoutAnyBusinessEffects(string key)
    {
        var caller = Caller();
        var response = await SendAsync(caller.Token, key, "Rejected");
        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await response.Content.ReadAsStringAsync()).Should().Be(
            "{\"type\":\"https://tools.ietf.org/html/rfc9110#section-15.5.21\",\"title\":\"Unprocessable Content\",\"status\":422,\"detail\":\"The Idempotency-Key header must be a valid GUID.\"}");
        await AssertEffectsAsync(caller, 0);
    }

    [Fact]
    public async Task InvalidCommand_DoesNotConsumeKey_AndCanBeCorrected()
    {
        var caller = Caller();
        var key = Guid.NewGuid().ToString();
        var invalid = await SendAsync(caller.Token, key, "");
        invalid.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        await AssertEffectsAsync(caller, 0);
        var valid = await SendAsync(caller.Token, key, "Corrected");
        valid.StatusCode.Should().Be(HttpStatusCode.Created);
        await AssertEffectsAsync(caller, 1);
    }

    [Fact]
    public async Task UnauthenticatedReplay_DoesNotBypassAuthorization()
    {
        var caller = Caller();
        var key = Guid.NewGuid().ToString();
        (await SendAsync(caller.Token, key, "Private item")).StatusCode.Should().Be(HttpStatusCode.Created);
        var response = await SendAsync(null, key, "Private item");
        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await response.Content.ReadAsStringAsync()).Should().BeEmpty();
        response.Headers.Should().NotContainKey("Idempotent-Replayed");
        await AssertEffectsAsync(caller, 1);
    }

#pragma warning disable EF1002 // DDL identifiers and the predicate come only from locally generated GUIDs.
    [Fact]
    public async Task LastLedgerWriteFailure_RollsBackItemOutboxAndKey_ThenAllowsRetry()
    {
        var caller = Caller();
        var key = Guid.NewGuid().ToString();
        var trigger = $"idempotency_fail_{Guid.NewGuid():N}";
        using var scope = fixture.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ExampleModuleDbContext>();
        await db.Database.ExecuteSqlRawAsync($"""
            CREATE FUNCTION example.{trigger}() RETURNS trigger AS $$
            BEGIN
              IF NEW.user_id = '{caller.Id}'::uuid THEN RAISE EXCEPTION 'test last-write failure'; END IF;
              RETURN NEW;
            END $$ LANGUAGE plpgsql;
            CREATE TRIGGER {trigger} BEFORE INSERT ON example.idempotency_entries
            FOR EACH ROW EXECUTE FUNCTION example.{trigger}();
            """);
        try
        {
            var failed = await SendAsync(caller.Token, key, "Atomic item");
            failed.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
            await AssertEffectsAsync(caller, 0);
            var keys = await db.Database.SqlQuery<int>(
                $"SELECT count(*)::int AS \"Value\" FROM example.idempotency_entries WHERE user_id = {caller.Id}").SingleAsync();
            keys.Should().Be(0);
        }
        finally
        {
            await db.Database.ExecuteSqlRawAsync($"DROP TRIGGER {trigger} ON example.idempotency_entries; DROP FUNCTION example.{trigger}();");
        }
        var retry = await SendAsync(caller.Token, key, "Atomic item");
        retry.StatusCode.Should().Be(HttpStatusCode.Created);
        await AssertEffectsAsync(caller, 1);
    }

#pragma warning restore EF1002

    [Fact]
    public async Task ResponseWriteLostAfterCommit_RetryReplaysCommittedResponseAndMetadata()
    {
        var caller = Caller();
        var key = Guid.NewGuid().ToString();
        using var factory = fixture.Factory.WithWebHostBuilder(builder => builder.ConfigureServices(
            services => services.AddSingleton<IStartupFilter, LoseResponseStartupFilter>()));
        using var client = factory.CreateClient();
        using var request = Request(caller.Token, key, "Committed item");
        request.Headers.Add("X-Test-Lose-Response", "true");
        var lost = await client.SendAsync(request);
        lost.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        await AssertEffectsAsync(caller, 1);
        var replay = await SendAsync(caller.Token, key, "Committed item");
        replay.StatusCode.Should().Be(HttpStatusCode.Created);
        replay.Headers.GetValues("Idempotent-Replayed").Should().Equal("true");
        using var list = JsonDocument.Parse(await ListAsync(caller.Token));
        var itemId = list.RootElement.GetProperty("items")[0].GetProperty("id").GetGuid();
        (await replay.Content.ReadAsStringAsync()).Should().Be($"{{\"itemId\":\"{itemId}\"}}");
        replay.Headers.Location!.OriginalString.Should().Be($"/api/v1/items/{itemId}");
        replay.Content.Headers.ContentType!.ToString().Should().Be("application/json; charset=utf-8");
        await AssertEffectsAsync(caller, 1);
    }

    [Fact]
    public async Task CommitAcknowledgmentLost_ExecutionStrategyReplaysInsteadOfRepeatingTheWrite()
    {
        var caller = Caller();
        var interceptor = new LoseCommitAcknowledgmentInterceptor();
        using var factory = fixture.Factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            services.AddDbContext<ExampleModuleDbContext>(options => options.AddInterceptors(interceptor))));
        using var client = factory.CreateClient();
        var key = Guid.NewGuid().ToString();
        using var request = Request(caller.Token, key, "Uncertain commit");
        var response = await client.SendAsync(request);
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        response.Headers.GetValues("Idempotent-Replayed").Should().Equal("true");
        interceptor.Failures.Should().Be(1);
        await AssertEffectsAsync(caller, 1);
        var replay = await SendAsync(caller.Token, key, "Uncertain commit");
        replay.StatusCode.Should().Be(HttpStatusCode.Created);
        (await replay.Content.ReadAsStringAsync()).Should().Be(await response.Content.ReadAsStringAsync());
        replay.Headers.Location.Should().Be(response.Headers.Location);
        replay.Content.Headers.ContentType.Should().Be(response.Content.Headers.ContentType);
        await AssertEffectsAsync(caller, 1);
    }

    [Fact]
    public async Task SameCallerAndKey_DifferentOwnerOperation_DoesNotReplayAnotherOperation()
    {
        var caller = Caller();
        var key = Guid.NewGuid().ToString();
        var first = await SendAsync(caller.Token, key, "Original operation");
        using var factory = ProbeFactory();
        using var client = factory.CreateClient();
        using var request = Request(caller.Token, key, "Alternate operation");
        request.RequestUri = new Uri("api/v1/idempotency-owner-probe", UriKind.Relative);
        var alternate = await client.SendAsync(request);
        alternate.StatusCode.Should().Be(HttpStatusCode.Created);
        (await alternate.Content.ReadAsStringAsync()).Should().NotBe(await first.Content.ReadAsStringAsync());
        await AssertEffectsAsync(caller, 2);
        using var retry = Request(caller.Token, key, "Alternate operation");
        retry.RequestUri = request.RequestUri;
        var replay = await client.SendAsync(retry);
        replay.StatusCode.Should().Be(HttpStatusCode.Created);
        (await replay.Content.ReadAsStringAsync()).Should().Be(await alternate.Content.ReadAsStringAsync());
        replay.Headers.GetValues("Idempotent-Replayed").Should().Equal("true");
        await AssertEffectsAsync(caller, 2);
    }

    [Fact]
    public async Task LegacyReplay_PublicHttp_IsScopedByMethodQueryPayloadAndCaller()
    {
        var caller = Caller();
        var other = Caller();
        var key = Guid.NewGuid().ToString();
        using var factory = ProbeFactory();
        using var client = factory.CreateClient();
        async Task<HttpResponseMessage> Probe(string token, HttpMethod method, string query, string name)
        {
            using var request = Request(token, key, name);
            request.RequestUri = new Uri("api/v1/idempotency-legacy-probe" + query, UriKind.Relative);
            request.Method = method;
            return await client.SendAsync(request);
        }
        var first = await Probe(caller.Token, HttpMethod.Post, "?x=1", "one");
        var replay = await Probe(caller.Token, HttpMethod.Post, "?x=1", "one");
        first.StatusCode.Should().Be(HttpStatusCode.Created);
        replay.StatusCode.Should().Be(first.StatusCode);
        (await replay.Content.ReadAsStringAsync()).Should().Be(await first.Content.ReadAsStringAsync());
        replay.Headers.Location.Should().Be(first.Headers.Location);
        replay.Content.Headers.ContentType!.ToString().Should().Be("text/plain; charset=utf-8");
        foreach (var response in new[]
        {
            await Probe(caller.Token, HttpMethod.Put, "?x=1", "one"),
            await Probe(caller.Token, HttpMethod.Patch, "?x=1", "one"),
            await Probe(caller.Token, HttpMethod.Post, "?x=2", "one"),
            await Probe(caller.Token, HttpMethod.Post, "?x=1", "two"),
            await Probe(other.Token, HttpMethod.Post, "?x=1", "one")
        })
        {
            response.StatusCode.Should().Be(HttpStatusCode.Created);
            (await response.Content.ReadAsStringAsync()).Should().NotBe(await first.Content.ReadAsStringAsync());
            response.Headers.Should().NotContainKey("Idempotent-Replayed");
        }
        // The test-only endpoint's counter is publicly returned; exactly six executions occurred.
        var last = await Probe(other.Token, HttpMethod.Post, "?x=1", "one");
        (await last.Content.ReadAsStringAsync()).Should().StartWith("6:");
    }

    private Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> ProbeFactory() =>
        fixture.Factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            services.AddSingleton<IEndpoint, ProbeEndpoint>()));

    private (Guid Id, string Token) Caller()
    {
        using var scope = fixture.CreateScope();
        var id = Guid.NewGuid();
        var jwt = scope.ServiceProvider.GetRequiredService<IJwtService>();
        return (id, jwt.GenerateAccessToken(id, "idempotency@example.com", [], roles: []));
    }

    private Task<HttpResponseMessage> SendAsync(string? token, string? key, string name) =>
        fixture.Client.SendAsync(Request(token, key, name));

    private static HttpRequestMessage Request(string? token, string? key, string name)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "api/v1/items")
        {
            Content = JsonContent.Create(new { name })
        };
        if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (key is not null) request.Headers.TryAddWithoutValidation("Idempotency-Key", key);
        return request;
    }

    private async Task<string> ListAsync(string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "api/v1/items?pageSize=100");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var response = await fixture.Client.SendAsync(request);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return await response.Content.ReadAsStringAsync();
    }

    private async Task AssertEffectsAsync((Guid Id, string Token) caller, int expected)
    {
        using var list = JsonDocument.Parse(await ListAsync(caller.Token));
        list.RootElement.GetProperty("items").GetArrayLength().Should().Be(expected);
        using var scope = fixture.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ExampleModuleDbContext>();
        // Verify the public Outbox seam, not a new ledger's implementation details.
        var businessEvents = await db.OutboxMessages.AsNoTracking()
            .Where(message => message.Type == "example.item-created").ToListAsync();
        var events = businessEvents.Where(message => message.Content.Contains(caller.Id.ToString(), StringComparison.Ordinal)).ToList();
        events.Should().HaveCount(expected);
        events.Select(message => message.RetryCount).Should().OnlyContain(count => count == 0);
    }

    private sealed class ProbeEndpoint : IEndpoint
    {
        private int _executions;

        public void MapEndpoint(IEndpointRouteBuilder app)
        {
            app.MapMethods("idempotency-legacy-probe", ["POST", "PUT", "PATCH"], async (HttpContext context) =>
            {
                using var reader = new StreamReader(context.Request.Body);
                var body = await reader.ReadToEndAsync();
                context.Response.Headers.Location = "/probe/created";
                return Results.Text($"{Interlocked.Increment(ref _executions)}:{body}",
                    "text/plain; charset=utf-8", statusCode: 201);
            }).RequireAuthorization();
            app.MapPost("idempotency-owner-probe", async (ExampleModuleDbContext db, ICurrentUser currentUser,
                TimeProvider time, HttpContext context, CancellationToken ct) =>
            {
                const string operation = "tests.example.items.alternate.v1";
                var result = await PostgresIdempotency.ExecuteAsync(db, currentUser.UserId, operation,
                    context.Request.Headers["Idempotency-Key"].ToString(), PostgresIdempotency.Fingerprint("alternate"),
                    async token =>
                    {
                        var item = Item.Create("Alternate operation", currentUser.UserId);
                        db.Items.Add(item);
                        db.Enqueue(new ExampleItemCreatedEvent(item.Id.Value, item.Name, item.UserId), time.GetUtcNow().UtcDateTime);
                        await db.SaveChangesAsync(token);
                        return new IdempotencyResponse(201, $"{{\"itemId\":\"{item.Id.Value}\"}}", "application/json; charset=utf-8");
                    }, time, ct);
                return result.Match<IResult>(response => response, errors => errors.ToProblemDetails());
            }).WithMetadata(new OwnerIdempotencyMetadata("tests.example.items.alternate.v1")).RequireAuthorization();
        }
    }

    private sealed class LoseCommitAcknowledgmentInterceptor : DbTransactionInterceptor
    {
        private int _failures;
        public int Failures => _failures;

        public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData,
            CancellationToken cancellationToken = default)
        {
            if (eventData.Context?.ChangeTracker.Entries<IdempotencyEntry>().Any() == true &&
                Interlocked.CompareExchange(ref _failures, 1, 0) == 0)
                throw new NpgsqlException("Test-only lost commit acknowledgment.", new IOException("Connection lost after commit."));
            return Task.CompletedTask;
        }
    }

    private sealed class LoseResponseStartupFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (context, continuation) =>
            {
                if (!context.Request.Headers.ContainsKey("X-Test-Lose-Response"))
                {
                    await continuation(context);
                    return;
                }
                var original = context.Response.Body;
                using var lost = new LoseFirstWriteStream();
                context.Response.Body = lost;
                try { await continuation(context); }
                finally { context.Response.Body = original; }
            });
            next(app);
        };
    }

    private sealed class LoseFirstWriteStream : MemoryStream
    {
        private bool _lost;
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (!_lost)
            {
                _lost = true;
                throw new IOException("Test-only response transport failure after business commit.");
            }
            return base.WriteAsync(buffer, cancellationToken);
        }
    }
}
