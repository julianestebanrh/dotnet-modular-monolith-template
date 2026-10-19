using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using ModularMonolith.IntegrationTests.Infrastructure;
using Testcontainers.PostgreSql;
using Testcontainers.Redis;

namespace ModularMonolith.IntegrationTests.Infrastructure;

/// <summary>
/// Captures the <c>OptionsValidationException</c> thrown by the Identity module's
/// <c>ValidateOnStart</c> pipeline when the Production environment boots with an
/// http:// <c>AppSettings:BaseUrl</c>. The http scheme would email password-reset and
/// email-confirmation tokens over plaintext HTTP — a clear, deterministic
/// production-only fail-fast that mirrors the <see cref="ProductionStartupFailureFixture"/>
/// shape (forwarded-headers fail-fast) but for the AppSettings gate.
///
/// Why a dedicated fixture (and not the existing
/// <see cref="ProductionStartupFailureFixture"/>):
///   1. The two fixtures assert against DIFFERENT exception messages — sharing one
///      fixture would couple two unrelated contracts and make both harder to read.
///   2. <see cref="ProductionStartupFailureFixture"/> is now fixed to use
///      <c>https://localhost</c> so the forwarded-headers failure is the one that
///      fires; otherwise the AppSettings gate fires first and the forwarded-headers
///      test's intent breaks.
///   3. xUnit collection-fixture construction cannot turn a synchronous throw into
///      a per-test assertion — capturing the exception here as <see cref="StartupException"/>
///      is the established pattern (see ProductionStartupFailureFixture).
///
/// Note: This fixture does NOT need to clear ForwardedHeaders config — when the
/// AppSettings gate fires during <c>builder.Build()</c> (ValidateOnStart) it does
/// so BEFORE <c>UseProductionForwardedHeaders</c> runs, so the forwarded-headers
/// fail-fast branch is irrelevant here. We DO include a trusted proxy as
/// defensive isolation: if anyone ever reorders registration so that
/// forwarded-headers runs before AppSettings validation, this fixture still
/// exercises the AppSettings gate exclusively.
/// </summary>
public sealed class ProductionAppSettingsHttpsStartupFailureFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:17-alpine")
        .Build();

    private readonly RedisContainer _redis = new RedisBuilder("redis:7-alpine")
        .Build();

    public WebApplicationFactory<Program>? Factory { get; private set; }

    /// <summary>
    /// The exception thrown by the host build, if any. <c>null</c> means the host
    /// built successfully (which would mean the AppSettings gate is not firing —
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
            // http:// in Production — this is what the test asserts the gate catches.
            ["AppSettings:BaseUrl"] = "http://prod.example.com",
            ["RateLimiting:PermitLimit"] = "10000",
            ["SmtpSettings:Host"] = "localhost",
            ["SmtpSettings:Port"] = "25",
#if (IncludePdf)
            ["Pdf:Gotenberg:BaseUrl"] = "http://localhost:1",
            ["Storage:Provider"] = "Local",
            ["Storage:Local:RootPath"] = Path.Combine(AppContext.BaseDirectory, "artifacts", "test-storage", Guid.NewGuid().ToString("N")),
#endif
            // Trusted proxy set so forwarded-headers doesn't fail before AppSettings
            // validation — keeps this fixture focused on the AppSettings gate.
            ["ForwardedHeaders:KnownProxies:0"] = "10.0.0.1",
        };

        var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Production");
                builder.ConfigureAppConfiguration((_, cfg) => cfg.AddInMemoryCollection(dict));
            });

        try
        {
            // Accessing Services triggers builder.Build(), which fires ValidateOnStart
            // for AppSettings. With Production + http BaseUrl, the scheme gate throws
            // OptionsValidationException (wrapped by the host in a TargetInvocationException
            // because WebApplicationFactory invokes Program through reflection).
            _ = factory.Services;
            StartupException = null;
        }
        catch (Exception ex)
        {
            // Unwrap AggregateException / TargetInvocationException-style wrappers so
            // the test sees the actual OptionsValidationException that the production
            // code threw — same convention as ProductionStartupFailureFixture.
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
[CollectionDefinition("MiddlewareBehaviour.ProductionAppSettingsStartupFailure")]
public sealed class ProductionAppSettingsHttpsStartupFailureCollection
    : ICollectionFixture<ProductionAppSettingsHttpsStartupFailureFixture>;
#pragma warning restore CA1711