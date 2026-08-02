using System.Net;
using System.Net.Http.Json;
using ModularMonolith.IntegrationTests.Infrastructure;

namespace ModularMonolith.IntegrationTests.Production;

/// <summary>
/// Integration tests for /health/ready and /health/live endpoints.
/// REQ-PH-01 (Postgres Unhealthy → 503; Redis/Hangfire Degraded → 200) and
/// REQ-PH-02 (liveness never fails because of external deps).
/// </summary>
[Collection("Integration")]
public sealed class HealthCheckEndpointsTests(IntegrationTestFixture fixture)
{
    private readonly HttpClient _client = fixture.Client;

    [Fact]
    public async Task HealthLive_Returns200_WhenAllDependenciesAreUp()
    {
        // REQ-PH-02 base case — liveness is always 200 regardless of deps.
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