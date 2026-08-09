using System.Net;
using System.Net.Http.Json;
using ModularMonolith.IntegrationTests.Infrastructure;

namespace ModularMonolith.IntegrationTests.Production;

/// <summary>
/// Integration tests for /health/ready and /health/live.
///
/// SCOPE WARNING — read before trusting these tests:
/// every test here runs with Postgres, Redis and Hangfire all HEALTHY, because the fixture starts
/// both containers and waits for them. That means the failure semantics these endpoints exist for
/// are NOT covered here:
///
///   - Postgres down → /health/ready returns 503 (the blocking Unhealthy case)
///   - Redis down → /health/ready still returns 200 (the non-blocking Degraded case)
///   - Hangfire unavailable → /health/ready still returns 200
///   - /health/live returns 200 while a dependency is actually down
///
/// What IS covered: the happy path, the response payload shape, and that /health/live filters to
/// the "self" check only. Proving the outage behaviour needs a fixture that can stop a container
/// mid-test (Testcontainers supports StopAsync) or point a check at a dead endpoint.
/// Until then, the Degraded/Unhealthy status-code mapping is verified by source inspection of
/// HealthCheckExtensions, not by these tests.
/// </summary>
[Collection("Integration")]
public sealed class HealthCheckEndpointsTests(IntegrationTestFixture fixture)
{
    private readonly HttpClient _client = fixture.Client;

    [Fact]
    public async Task HealthLive_Returns200_WhenAllDependenciesAreUp()
    {
        // Happy path only. This does NOT show liveness is independent of dependencies,
        // because every dependency is up while it runs.
        var response = await _client.GetAsync("/health/live");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task HealthReady_Returns200_WhenAllDependenciesAreUp()
    {
        // REQ-PH-01 happy path — Postgres + Redis + Hangfire all reachable → 200.
        var response = await _client.GetAsync("/health/ready");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task HealthReady_Body_IsJson_WithPerCheckStatusEntries()
    {
        // UIResponseWriter emits JSON containing a status entry per registered check.
        // We verify Postgres, Redis, and Hangfire are all tagged and reporting healthy.
        var response = await _client.GetAsync("/health/ready");

        response.Content.Headers.ContentType?.MediaType
            .Should().Be("application/json");

        var body = await response.Content.ReadFromJsonAsync<HealthCheckBody>();
        body.Should().NotBeNull();
        body!.Status.Should().Be("Healthy");

        body.Entries.Keys.Should().Contain("postgres");
        body.Entries.Keys.Should().Contain("redis");
        body.Entries.Keys.Should().Contain("hangfire");

        body.Entries["postgres"].Status.Should().Be("Healthy");
        body.Entries["redis"].Status.Should().Be("Healthy");
        body.Entries["hangfire"].Status.Should().Be("Healthy");

        // All readiness checks carry the "ready" tag.
        body.Entries["postgres"].Tags.Should().Contain("ready");
        body.Entries["redis"].Tags.Should().Contain("ready");
        body.Entries["hangfire"].Tags.Should().Contain("ready");
    }

    [Fact]
    public async Task HealthLive_Body_ContainsOnlySelfCheck()
    {
        // REQ-PH-02: liveness MUST NOT include any external dependency check.
        // The "self" check is registered by ServiceDefaults; readiness checks must
        // not bleed into the liveness payload.
        var response = await _client.GetAsync("/health/live");

        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var body = await response.Content.ReadFromJsonAsync<HealthCheckBody>();
        body.Should().NotBeNull();
        body!.Entries.Keys.Should().Contain("self");
        body.Entries.Keys.Should().NotContain("postgres");
        body.Entries.Keys.Should().NotContain("redis");
        body.Entries.Keys.Should().NotContain("hangfire");
    }

    // Shape of the HealthCheck UI response writer JSON payload.
    private sealed class HealthCheckBody
    {
        public string Status { get; set; } = "";
        public Dictionary<string, HealthCheckEntry> Entries { get; set; } = [];
    }

    private sealed class HealthCheckEntry
    {
        public string Status { get; set; } = "";
        public List<string> Tags { get; set; } = [];
    }
}