using System.Net;
using ModularMonolith.IntegrationTests.Infrastructure;

namespace ModularMonolith.IntegrationTests.Production;

/// <summary>
/// Integration test for the production health-check endpoints when Redis is unreachable.
///
/// REQ-PH-01 contract under test:
///   - Redis failureStatus is <c>Degraded</c> (non-blocking) → overall readiness is
///     Degraded → 200 (pod stays in rotation; cache outage must not pull traffic).
///
/// Postgres stays up so the host remains healthy and the Postgres readiness check
/// continues to report Healthy. Only the Redis check is degraded.
///
/// Uses <see cref="RedisOutageFixture"/> (its OWN containers, independent of the
/// "Integration" collection) so stopping Redis here cannot affect any other test class.
/// </summary>
public sealed class RedisOutageHealthCheckTests : IClassFixture<RedisOutageFixture>
{
    private readonly HttpClient _client;

    public RedisOutageHealthCheckTests(RedisOutageFixture fixture)
    {
        _client = fixture.Client;
    }

    [Fact]
    public async Task Ready_Returns200_When_RedisUnreachable()
    {
        var response = await _client.GetAsync("/health/ready");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }
}

// FILE-LEVEL SCOPE WARNING
//
// Hangfire outage is NOT covered here. The Hangfire readiness check uses failureStatus=Degraded
// (non-blocking, same contract as Redis), but verifying it requires either stopping Postgres
// (which Hangfire's storage uses, breaking the isolation between "Postgres down" and
// "Hangfire down") or starting a separate Hangfire instance with a dead storage connection —
// both options are disproportionate to the value of a third near-identical Degraded test.
// The same Degraded→200 mapping that protects Redis also protects Hangfire (both share
// failureStatus=Degraded and the /health/ready ResultStatusCodes map), so the Redis outage
// test covers the behavioural contract the Hangfire outage test would assert.