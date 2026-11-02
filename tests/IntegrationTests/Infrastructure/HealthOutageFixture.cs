using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.FeatureManagement;
using ModularMonolith.Modules.Identity.Infrastructure.Persistence;
using ModularMonolith.Modules.Identity.Infrastructure.Seeders;
using ModularMonolith.Modules.Notifications.Application;
using ModularMonolith.Shared.Infrastructure.Auditing;
using Testcontainers.PostgreSql;
using Testcontainers.Redis;

namespace ModularMonolith.IntegrationTests.Infrastructure;

/// <summary>
/// Base fixture for outage scenario tests.
///
/// Why this exists:
///   <see cref="IntegrationTestFixture"/> owns SHARED, collection-scoped containers that
///   59 other integration tests depend on. Stopping a container in that fixture would
///   break unrelated tests, intermittently, which is worse than no test at all.
///   This fixture starts its OWN Postgres + Redis containers and stops them mid-test,
///   so no outage can leak into the "Integration" collection.
///
/// Lifecycle:
///   1. Start BOTH containers (Postgres + Redis).
///   2. Build the WebApplicationFactory with config pointing at those containers.
///   3. Run EF migrations + Identity seed (Postgres must be alive at this point).
///   4. Subclass stops the relevant container BEFORE any test runs.
///   5. Tests assert on the resulting health-check status codes.
/// </summary>
public abstract class HealthOutageFixtureBase : IAsyncLifetime, IDisposable
{
    protected PostgreSqlContainer Postgres { get; } = new PostgreSqlBuilder("postgres:17-alpine")
        .Build();

    protected RedisContainer Redis { get; } = new RedisBuilder("redis:7-alpine")
        .Build();

    public Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> Factory { get; private set; } = null!;

    public HttpClient Client { get; private set; } = null!;

    protected virtual bool StopRedisBeforeStartup => false;

    private System.Net.Sockets.TcpListener? _deadRedis;
    private Task? _deadRedisLoop;
    private int _disposed;
    private readonly CancellationTokenSource _deadRedisStop = new();

    /// <summary>Loopback port whose connections are closed at once; set only when Redis is stopped before startup.</summary>
    public int UnavailableRedisPort { get; private set; }

    public virtual async Task InitializeAsync()
    {
        await Task.WhenAll(Postgres.StartAsync(), Redis.StartAsync());
        var redisConnectionString = Redis.GetConnectionString();
        if (StopRedisBeforeStartup)
        {
            await Redis.StopAsync();
            // The stopped container's host port is free again and another container of the suite may claim it, so a
            // Redis client would talk to a different protocol and wait out its timeout. Point the application at a
            // loopback listener that accepts and closes every connection: clients fail fast and the port stays ours.
            _deadRedis = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            _deadRedis.Start();
            UnavailableRedisPort = ((System.Net.IPEndPoint)_deadRedis.LocalEndpoint).Port;
            _deadRedisLoop = Task.Run(async () =>
            {
                try
                {
                    while (true)
                        (await _deadRedis.AcceptTcpClientAsync(_deadRedisStop.Token)).Dispose();
                }
                catch (OperationCanceledException)
                {
                    // Fixture disposed.
                }
                catch (ObjectDisposedException)
                {
                    // Listener stopped during disposal.
                }
            });
            redisConnectionString = $"127.0.0.1:{UnavailableRedisPort}";
        }

        Factory = new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.ConfigureAppConfiguration((_, cfg) =>
                {
                    cfg.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["ConnectionStrings:appdb"] = Postgres.GetConnectionString(),
                        ["ConnectionStrings:Database"] = Postgres.GetConnectionString(),
                        ["ConnectionStrings:redis"] = redisConnectionString,
                        ["JwtSettings:Secret"] = "test-secret-key-minimum-32-chars-long!!",
                        ["JwtSettings:Issuer"] = "ModularMonolith",
                        ["JwtSettings:Audience"] = "ModularMonolith",
                        ["JwtSettings:AccessTokenMinutes"] = "15",
                        ["JwtSettings:RefreshTokenDays"] = "7",
                        ["AppSettings:BaseUrl"] = "http://localhost",
                        ["RateLimiting:PermitLimit"] = "10000",
                        ["RateLimiting:AuthPermitLimit"] = "10000",
                        ["SmtpSettings:Host"] = "localhost",
                        ["SmtpSettings:Port"] = "25",
#if (IncludePdf)
                        ["Pdf:Gotenberg:BaseUrl"] = "http://localhost:1",
                        ["Storage:Provider"] = "Local",
                        ["Storage:Local:RootPath"] = Path.Combine(AppContext.BaseDirectory, "artifacts", "test-storage", Guid.NewGuid().ToString("N")),
#endif
                    });
                });

                builder.ConfigureTestServices(services =>
                {
#if (IncludePdf)
                    services.RemoveGotenbergReadinessCheck();
#endif
                    var emailDescriptor = services.FirstOrDefault(
                        d => d.ServiceType == typeof(IEmailSender));
                    if (emailDescriptor is not null)
                        services.Remove(emailDescriptor);

                    services.AddSingleton<IEmailSender>(new FakeEmailSender());

                    var fmDescriptor = services.FirstOrDefault(
                        d => d.ServiceType == typeof(IFeatureManager));
                    if (fmDescriptor is not null)
                        services.Remove(fmDescriptor);

                    services.AddSingleton<IFeatureManager>(new FakeFeatureManager());
                });
            });

        Client = Factory.CreateClient();

        // Guard against health checks that hang on a closed port — fail the test fast
        // rather than letting the assertion sit on a dead connection.
        Client.Timeout = TimeSpan.FromSeconds(15);

        await using var scope = Factory.Services.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        await sp.GetRequiredService<SharedAuditDbContext>().Database.MigrateAsync();
        await sp.GetRequiredService<IdentityModuleDbContext>().Database.MigrateAsync();

        var seeder = sp.GetRequiredService<IdentitySeeder>();
        await seeder.SeedAsync();
    }

    public async Task DisposeAsync()
    {
        Client.Dispose();
        await Factory.DisposeAsync();
        await Postgres.DisposeAsync();
        await Redis.DisposeAsync();
        Dispose();
    }

    public void Dispose()
    {
        // xUnit calls Dispose after DisposeAsync; the second call must be a no-op.
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
        _deadRedisStop.Cancel();
        _deadRedis?.Stop();
        _deadRedisLoop?.Wait(TimeSpan.FromSeconds(5));
        _deadRedisStop.Dispose();
        GC.SuppressFinalize(this);
    }
}

/// <summary>
/// Variant where Postgres is unreachable.
///
/// Starts both containers so the host can boot and migrations can succeed. After
/// startup, Postgres is stopped. Redis stays up so the Redis readiness check still
/// reports Healthy — the test isolates Postgres as the dependency that is down.
/// </summary>
public sealed class PostgresOutageFixture : HealthOutageFixtureBase
{
    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        await Postgres.StopAsync();
    }
}

/// <summary>
/// Variant where Redis is unreachable.
///
/// Stops Redis BEFORE creating the host, proving startup and requests need only PostgreSQL.
/// The stopped container's assigned address is retained in configuration.
/// </summary>
public sealed class RedisOutageFixture : HealthOutageFixtureBase
{
    protected override bool StopRedisBeforeStartup => true;
}