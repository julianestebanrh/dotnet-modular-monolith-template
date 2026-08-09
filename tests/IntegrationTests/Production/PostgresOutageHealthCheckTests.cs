using System.Net;
using ModularMonolith.IntegrationTests.Infrastructure;

namespace ModularMonolith.IntegrationTests.Production;

/// <summary>
/// Integration tests for the production health-check endpoints when Postgres is unreachable.
///
/// SCOPE NOTE (intentional, narrow): only Postgres outages are covered here.
/// Redis outages live in <see cref="RedisOutageHealthCheckTests"/> and run against a
/// separate fixture so they cannot interfere with this scenario. Hangfire outages
/// are NOT covered — see the file-level SCOPE WARNING at the bottom.
///
/// REQ-PH-01 contract under test:
///   - Postgres failureStatus is <c>Unhealthy</c> → overall readiness is Unhealthy → 503
///     (k8s pulls traffic — the blocking case).
///   - /health/live filters to the "self" check only → 200 regardless of Postgres state
///     (REQ-PH-02 liveness isolation).
///
/// These tests use <see cref="PostgresOutageFixture"/> (its OWN containers, independent
/// of the "Integration" collection) so the outage cannot affect any other test class.
/// </summary>
public sealed class PostgresOutageHealthCheckTests : IClassFixture<PostgresOutageFixture>
{
    private readonly HttpClient _client;

    public PostgresOutageHealthCheckTests(PostgresOutageFixture fixture)
    {
        _client = fixture.Client;
    }

    [Fact]
    public async Task Ready_Returns503_When_PostgresUnreachable()
    {
        var response = await _client.GetAsync("/health/ready");

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
    }

    [Fact]
    public async Task Live_Returns200_When_PostgresUnreachable()
    {
        var response = await _client.GetAsync("/health/live");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }
}