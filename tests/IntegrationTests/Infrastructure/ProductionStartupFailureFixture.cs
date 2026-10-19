using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using ModularMonolith.IntegrationTests.Infrastructure;
using Testcontainers.PostgreSql;
using Testcontainers.Redis;

namespace ModularMonolith.IntegrationTests.Infrastructure;

/// <summary>
/// Captures the exception thrown by the forwarded-headers middleware when the
/// Production environment boots without a configured trusted proxy/network
/// (Layer 3 of the fail-closed contract). The exception is raised during
/// <c>WebApplicationFactory&lt;Program&gt;</c>'s host build — accessing
/// <c>Factory.Services</c> triggers the build, which calls
/// <c>UseProductionForwardedHeaders</c>, which throws.
///
/// This fixture exists because xUnit collection-fixture construction
/// (<c>InitializeAsync</c>) cannot catch a synchronous throw from the host
/// build and turn it into a per-test assertion — a thrown fixture poisons
/// the whole collection. By capturing the throw ourselves inside
/// <see cref="InitializeAsync"/> we expose it as a plain property that the
/// test can assert against.
/// </summary>
public sealed class ProductionStartupFailureFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:17-alpine")
        .Build();

    private readonly RedisContainer _redis = new RedisBuilder("redis:7-alpine")
        .Build();

    public WebApplicationFactory<Program>? Factory { get; private set; }

    /// <summary>
    /// The exception thrown by the host build, if any. <c>null</c> means the
    /// host built successfully (which would mean Layer 3 is not firing —
    /// i.e. the test failed).
    /// </summary>
    public Exception? StartupException { get; private set; }

    public async Task InitializeAsync()
    {
        await Task.WhenAll(_postgres.StartAsync(), _redis.StartAsync());

        var dict = new Dictionary<string, string?>
        {
            ["ConnectionStrings:appdb"] = _postgres.GetConnectionString(),
            ["ConnectionStrings:Database"] = _postgres.GetConnectionString(),
            ["ConnectionStrings:redis"] = _redis.GetConnectionString(),
            ["JwtSettings:Secret"] = "test-secret-key-minimum-32-chars-long!!",
            ["JwtSettings:Issuer"] = "ModularMonolith",
            ["JwtSettings:Audience"] = "ModularMonolith",
            ["JwtSettings:AccessTokenMinutes"] = "15",
            ["JwtSettings:RefreshTokenDays"] = "7",
            // REQ-BURL-01 — MUST be https in Production, otherwise the AppSettings
            // scheme gate fires first and the forwarded-headers test below would
            // capture the wrong exception. This fixture's whole purpose is to
            // assert the forwarded-headers fail-fast specifically.
            ["AppSettings:BaseUrl"] = "https://localhost",
            ["RateLimiting:PermitLimit"] = "10000",
            ["SmtpSettings:Host"] = "localhost",
            ["SmtpSettings:Port"] = "25",
#if (IncludePdf)
            ["Pdf:Gotenberg:BaseUrl"] = "http://localhost:1",
            ["Storage:Provider"] = "Local",
            ["Storage:Local:RootPath"] = Path.Combine(AppContext.BaseDirectory, "artifacts", "test-storage", Guid.NewGuid().ToString("N")),
#endif
            // NO ForwardedHeaders:* — exercises the "Production fails to start" path.
        };

        var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Production");
                builder.ConfigureAppConfiguration((_, cfg) => cfg.AddInMemoryCollection(dict));
            });

        try
        {
            // Accessing Services triggers builder.Build(), which calls
            // UseProductionForwardedHeaders. With Production + no trusted proxy,
            // that throws InvalidOperationException (Layer 3 of the fail-closed contract).
            _ = factory.Services;
            StartupException = null;
        }
        catch (Exception ex)
        {
            // Unwrap AggregateException / TargetInvocationException-style wrappers
            // so the test sees the actual InvalidOperationException that the
            // production code threw. WebApplicationFactory may wrap host-build
            // exceptions in a TargetInvocationException when the entry point
            // is invoked through reflection.
            StartupException = ex.InnerException ?? ex;
        }

        Factory = factory;
    }

    public async Task DisposeAsync()
    {
        if (Factory is not null)
            await Factory.DisposeAsync();
        await _postgres.DisposeAsync();
        await _redis.DisposeAsync();
    }
}

#pragma warning disable CA1711 // xUnit requires this exact naming pattern for collection fixtures
[CollectionDefinition("MiddlewareBehaviour.ProductionStartupFailure")]
public sealed class ProductionStartupFailureCollection : ICollectionFixture<ProductionStartupFailureFixture>;
#pragma warning restore CA1711
