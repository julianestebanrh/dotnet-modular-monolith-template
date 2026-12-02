using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using ModularMonolith.IntegrationTests.Infrastructure;

namespace ModularMonolith.IntegrationTests.Production;

public sealed class RedisUnresponsiveReadinessTests(RedisOutageFixture fixture) : IClassFixture<RedisOutageFixture>
{
    [Fact]
    public async Task Ready_StaysBoundedAndOk_WhenRedisAcceptsConnectionsButNeverAnswers()
    {
        // A refused connection fails fast; a Redis that accepts and stays silent (packet loss, overloaded node) makes
        // the client wait out its own timeouts, which would outlast a platform readiness probe.
        var silent = new TcpListener(IPAddress.Loopback, 0);
        silent.Start();
        var held = new List<TcpClient>();
        using var stop = new CancellationTokenSource();
        var accepting = Task.Run(async () =>
        {
            try
            {
                while (true)
                    held.Add(await silent.AcceptTcpClientAsync(stop.Token));
            }
            catch (OperationCanceledException)
            {
                // Test finished.
            }
        });
        try
        {
            var port = ((IPEndPoint)silent.LocalEndpoint).Port;
            await using var factory = fixture.Factory.WithWebHostBuilder(builder =>
                builder.ConfigureAppConfiguration((_, cfg) => cfg.AddInMemoryCollection(
                    new Dictionary<string, string?> { ["ConnectionStrings:redis"] = $"127.0.0.1:{port}" })));
            using var client = factory.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(30);

            var timer = Stopwatch.StartNew();
            using var response = await client.GetAsync("/health/ready");
            timer.Stop();

            response.StatusCode.Should().Be(HttpStatusCode.OK, "Redis is a cache; its failure is Degraded, not Unhealthy");
            timer.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(4),
                "readiness must not wait out the Redis client's own timeouts");
        }
        finally
        {
            await stop.CancelAsync();
            silent.Stop();
            await accepting;
            foreach (var connection in held)
                connection.Dispose();
        }
    }
}
