using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Mvc.Testing;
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
/// IStartupFilter that wraps the entire pipeline with a single piece of test-only middleware
/// that:
///   1. Sets <c>Connection.RemoteIpAddress</c> to a fixture-configured IP if the host
///      hasn't already set one — <c>WebApplicationFactory</c>'s in-process transport
///      delivers requests with a null source IP by default, which would otherwise make
///      the forwarded-headers middleware reject every X-Forwarded-For header (it never
///      trusts null). The IP comes from the factory's <see cref="MiddlewareBehaviourFactoryOptions.ProbeRemoteIp"/>
///      via <c>HttpContext.Items["ProbeRemoteIp"]</c>.
///   2. After the inner pipeline has run, copies the resolved IP onto the response as
///      <c>X-Test-RemoteIp</c> so tests can observe what the forwarded-headers middleware
///      actually did without needing a dedicated probe endpoint.
/// </summary>
internal sealed class TestProbeStartupFilter : IStartupFilter
{
    private readonly string? _probeRemoteIp;

    public TestProbeStartupFilter(string? probeRemoteIp)
    {
        _probeRemoteIp = probeRemoteIp;
    }

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
    {
        return app =>
        {
            app.Use(TestProbeMiddleware);
            next(app);
        };
    }

    private async Task TestProbeMiddleware(HttpContext context, RequestDelegate next)
    {
        if (context.Connection.RemoteIpAddress is null
            && _probeRemoteIp is not null
            && System.Net.IPAddress.TryParse(_probeRemoteIp, out var parsed))
        {
            context.Connection.RemoteIpAddress = parsed;
        }

        // Register the header writer via OnStarting so it runs just before the response
        // is flushed — by then the forwarded-headers middleware has already rewritten
        // RemoteIpAddress, and the headers dictionary is still mutable.
        context.Response.OnStarting(static state =>
        {
            var ctx = (HttpContext)state;
            ctx.Response.Headers["X-Test-RemoteIp"] =
                ctx.Connection.RemoteIpAddress?.ToString() ?? "null";
            ctx.Response.Headers["X-Test-Scheme"] = ctx.Request.Scheme;
            return Task.CompletedTask;
        }, context);

        await next(context);
    }
}

/// <summary>
/// Test-only <see cref="WebApplicationFactory{TEntryPoint}"/> for asserting
/// behaviour of production middleware that the shared
/// <see cref="IntegrationTestFixture"/> cannot cover:
///   - GAP 1: enforced CSP in Production (the shared fixture is Development-only).
///   - GAP 3: forwarded-headers behaviour observed via <c>Connection.RemoteIpAddress</c>
///            on a real response. The <see cref="TestProbeStartupFilter"/> echoes the
///            resolved IP back on the response as <c>X-Test-RemoteIp</c>.
///   - GAP 2 (attempted): HSTS emission over a request that the forwarded-headers
///            middleware can rewrite to <c>https</c> via <c>X-Forwarded-Proto</c>.
/// The probe lives ONLY in this factory's services — production code in <c>src/Api</c>
/// is not touched.
/// </summary>
public class MiddlewareBehaviourFactory : IAsyncLifetime
{
    private readonly MiddlewareBehaviourFactoryOptions _options;

    private readonly PostgreSqlContainer _postgres =
        new PostgreSqlBuilder("postgres:17-alpine").Build();

    private readonly RedisContainer _redis =
        new RedisBuilder("redis:7-alpine").Build();

    public WebApplicationFactory<Program> Factory { get; private set; } = null!;

    public HttpClient Client => Factory.CreateClient();

    public MiddlewareBehaviourFactory(MiddlewareBehaviourFactoryOptions options)
    {
        _options = options;
    }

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
            // REQ-BURL-01 — https:// scheme is REQUIRED in Production (AppSettings
            // startup validation fails fast on http + Production). Production-environment
            // fixtures (ProductionEnvironmentFixture) build with "Production" below and
            // therefore MUST use https:// — otherwise the AppSettings gate would throw
            // before any forwarded-headers / HSTS test could run. Non-Production fixtures
            // keep http://localhost for local iteration, mirroring the non-Production
            // branch of the AppSettings scheme validator.
            ["AppSettings:BaseUrl"] = string.Equals(_options.Environment, "Production", StringComparison.Ordinal)
                ? "https://localhost"
                : "http://localhost",
            ["RateLimiting:PermitLimit"] = _options.PermitLimit.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["RateLimiting:AuthPermitLimit"] = _options.AuthPermitLimit.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["RateLimiting:AdminPermitLimit"] = _options.AdminPermitLimit.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["RateLimiting:ExportPermitLimit"] = _options.ExportPermitLimit.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["RateLimiting:ExportWindowSeconds"] = _options.ExportWindowSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["SmtpSettings:Host"] = "localhost",
            ["SmtpSettings:Port"] = "25",
            // Production still validates transport settings when delivery uses FakeEmailSender.
            ["SmtpSettings:FromEmail"] = "fixture@example.test",
#if (IncludePdf)
            ["Pdf:Gotenberg:BaseUrl"] = "http://localhost:1",
            ["Storage:Provider"] = "Local",
            ["Storage:Local:RootPath"] = Path.Combine(AppContext.BaseDirectory, "artifacts", "test-storage", Guid.NewGuid().ToString("N")),
#endif
        };

        if (_options.TrustedProxy is not null)
            dict["ForwardedHeaders:KnownProxies:0"] = _options.TrustedProxy;

        Factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                if (_options.Environment is not null)
                    builder.UseEnvironment(_options.Environment);

                builder.ConfigureAppConfiguration((_, cfg) =>
                {
                    cfg.AddInMemoryCollection(dict);
                });

                builder.ConfigureTestServices(services =>
                {
#if (IncludePdf)
                    services.RemoveGotenbergReadinessCheck();
#endif
                    ReplaceWithFakeEmailSender(services);
                    ReplaceWithFakeFeatureManager(services);
                    services.AddSingleton<IStartupFilter>(_ => new TestProbeStartupFilter(_options.ProbeRemoteIp));
                });
            });

        await using var scope = Factory.Services.CreateAsyncScope();
        var sp = scope.ServiceProvider;

        await sp.GetRequiredService<SharedAuditDbContext>().Database.MigrateAsync();
        await sp.GetRequiredService<IdentityModuleDbContext>().Database.MigrateAsync();
        await sp.GetRequiredService<IdentitySeeder>().SeedAsync();
    }

    private static void ReplaceWithFakeEmailSender(IServiceCollection services)
    {
        var descriptor = services.FirstOrDefault(d => d.ServiceType == typeof(IEmailSender));
        if (descriptor is not null)
            services.Remove(descriptor);

        services.AddSingleton<IEmailSender>(new FakeEmailSender());
    }

    private static void ReplaceWithFakeFeatureManager(IServiceCollection services)
    {
        var descriptor = services.FirstOrDefault(d => d.ServiceType == typeof(IFeatureManager));
        if (descriptor is not null)
            services.Remove(descriptor);

        services.AddSingleton<IFeatureManager>(new FakeFeatureManager());
    }

    public async Task DisposeAsync()
    {
        await Factory.DisposeAsync();
        await _postgres.DisposeAsync();
        await _redis.DisposeAsync();
    }
}

#pragma warning disable CA1711
public sealed class ProductionEnvironmentFixture : MiddlewareBehaviourFactory
{
    /// <summary>
    /// Configures the Production environment AND a trusted proxy, because the
    /// forwarded-headers middleware refuses to start in Production with an empty
    /// allowlist (Layer 3 of the fail-closed contract). Without
    /// <c>TrustedProxy = "10.0.0.1"</c> here, the factory's
    /// <c>WebApplicationFactory</c> build would throw <c>InvalidOperationException</c>
    /// before any test method could run.
    /// </summary>
    public ProductionEnvironmentFixture()
        : base(new MiddlewareBehaviourFactoryOptions
        {
            Environment = "Production",
            TrustedProxy = "10.0.0.1",
            ProbeRemoteIp = "10.0.0.1",
        })
    {
    }
}

public sealed class TrustedProxyFixture : MiddlewareBehaviourFactory
{
    /// <summary>
    /// TrustedProxy = 10.0.0.5 and ProbeRemoteIp = 10.0.0.5 so the test
    /// transport-level source IP IS in the trusted-proxy list. The multi-hop
    /// ForwardLimit test uses X-Forwarded-For chains that include 10.0.0.5 as
    /// the rightmost hop; because the middleware peels hops right-to-left and
    /// only continues while the current RemoteIpAddress is in the trusted list,
    /// pinning the trusted proxy to the rightmost hop lets the test actually
    /// differentiate ForwardLimit=1 from ForwardLimit=5 (a single trusted
    /// proxy earlier in the chain would always break after one hop regardless
    /// of the limit).
    /// </summary>
    public TrustedProxyFixture()
        : base(new MiddlewareBehaviourFactoryOptions
        {
            Environment = "Development",
            TrustedProxy = "10.0.0.5",
            ProbeRemoteIp = "10.0.0.5",
        })
    {
    }
}

public sealed class RateLimitedFixture : MiddlewareBehaviourFactory
{
    public RateLimitedFixture()
        : base(new MiddlewareBehaviourFactoryOptions
        {
            Environment = "Development",
            TrustedProxy = "10.0.0.5",
            ProbeRemoteIp = "10.0.0.5",
            PermitLimit = 3,
        })
    {
    }
}

public sealed class AuthAccountRateLimitedFixture : MiddlewareBehaviourFactory
{
    /// <summary>
    /// Configures a tight <c>AuthPermitLimit = 3</c> so the auth-policy bucket
    /// exhausts in three requests, and a permissive global <c>PermitLimit</c>
    /// (10 000) so the global IP-based limiter never fires first. The fixture
    /// also sets up the trusted proxy and probe IP exactly like
    /// <see cref="RateLimitedFixture"/> so tests can vary
    /// <c>X-Forwarded-For</c> and observe how the partition key changes when
    /// the body carries an <c>email</c>.
    /// </summary>
    public AuthAccountRateLimitedFixture()
        : base(new MiddlewareBehaviourFactoryOptions
        {
            Environment = "Development",
            TrustedProxy = "10.0.0.5",
            ProbeRemoteIp = "10.0.0.5",
            PermitLimit = 10_000,
            AuthPermitLimit = 3,
        })
    {
    }
}

public sealed class AdminAndExportRateLimitedFixture : MiddlewareBehaviourFactory
{
    /// <summary>
    /// Configures TIGHT <c>AdminPermitLimit = 3</c> and <c>ExportPermitLimit = 2</c>
    /// so the new named limiters exhaust in a handful of requests, and a
    /// permissive <c>PermitLimit</c> / <c>AuthPermitLimit</c> (10 000) so the
    /// global IP-based limiter and the existing auth-policy IP-based limiter
    /// never fire first — failures here are caused by the new policies' partition
    /// keys, not by either of the upstream limiters.
    ///
    /// <c>ExportWindowSeconds = 3</c> shortens the export-policy window so the
    /// test does not have to wait for an hour before re-running. The
    /// export-policy window is intentionally INDEPENDENT of the admin/auth
    /// window — the production default is 5/hour, not 5/minute — and the
    /// shortened value still exercises the FixedWindow semantics correctly.
    /// </summary>
    public AdminAndExportRateLimitedFixture()
        : base(new MiddlewareBehaviourFactoryOptions
        {
            Environment = "Development",
            TrustedProxy = "10.0.0.5",
            ProbeRemoteIp = "10.0.0.5",
            PermitLimit = 10_000,
            AuthPermitLimit = 10_000,
            AdminPermitLimit = 3,
            ExportPermitLimit = 2,
            ExportWindowSeconds = 3,
        })
    {
    }
}

public sealed class UntrustedProxyFixture : MiddlewareBehaviourFactory
{
    /// <summary>
    /// SCOPE NOTE — why this fixture pins a non-loopback trusted proxy.
    /// ASP.NET Core's <c>ForwardedHeadersMiddleware</c> only checks the source IP
    /// against <c>KnownProxies</c>/<c>KnownIPNetworks</c> when at least one of
    /// those lists is non-empty (see
    /// <c>checkKnownIps = KnownIPNetworks.Count > 0 || KnownProxies.Count > 0</c>
    /// in <c>ForwardedHeadersMiddleware.ApplyForwarders</c>). With the fail-closed
    /// contract, an empty allowlist now means "middleware is not registered" (Layer 2
    /// of the fix), so the rejection path is reachable via a different mechanism
    /// — see <see cref="UnconfiguredForwardedHeadersFixture"/>.
    ///
    /// This fixture covers the complementary scenario: the middleware IS registered
    /// (a trusted proxy is configured), and the request comes from a source that is
    /// NOT in the trusted list. The middleware must break out of the loop on the
    /// first iteration and leave RemoteIpAddress alone. This proves the framework's
    /// own per-source allowlist check works — a regression where 127.0.0.0/8 became
    /// trusted again would slip past the "middleware not registered" assertion.
    /// </summary>
    public UntrustedProxyFixture()
        : base(new MiddlewareBehaviourFactoryOptions
        {
            Environment = "Development",
            TrustedProxy = "10.0.0.1",
            ProbeRemoteIp = "127.0.0.1",
        })
    {
    }
}

public sealed class UnconfiguredForwardedHeadersFixture : MiddlewareBehaviourFactory
{
    /// <summary>
    /// Exercises Layer 1/2 of the fail-closed contract: no trusted proxy is
    /// configured, the Development environment is used so Layer 3 (Production
    /// fail-fast) does not fire, and the test probe stamps the transport-level
    /// source IP to 10.0.0.1 so we have a deterministic value to assert against.
    /// With this configuration, the forwarded-headers middleware MUST NOT be
    /// registered at all — a forged <c>X-Forwarded-For</c> must therefore leave
    /// <c>Connection.RemoteIpAddress</c> at the probe value.
    /// </summary>
    public UnconfiguredForwardedHeadersFixture()
        : base(new MiddlewareBehaviourFactoryOptions
        {
            Environment = "Development",
            // No TrustedProxy — exercises the "no middleware registered" path.
            ProbeRemoteIp = "10.0.0.1",
        })
    {
    }
}

[CollectionDefinition("MiddlewareBehaviour.ProductionEnvironment")]
public sealed class ProductionEnvironmentCollection : ICollectionFixture<ProductionEnvironmentFixture>;

[CollectionDefinition("MiddlewareBehaviour.TrustedProxy")]
public sealed class TrustedProxyCollection : ICollectionFixture<TrustedProxyFixture>;

[CollectionDefinition("MiddlewareBehaviour.UntrustedProxy")]
public sealed class UntrustedProxyCollection : ICollectionFixture<UntrustedProxyFixture>;

[CollectionDefinition("MiddlewareBehaviour.RateLimited")]
public sealed class RateLimitedCollection : ICollectionFixture<RateLimitedFixture>;

[CollectionDefinition("MiddlewareBehaviour.AuthAccountRateLimited")]
public sealed class AuthAccountRateLimitedCollection : ICollectionFixture<AuthAccountRateLimitedFixture>;

[CollectionDefinition("MiddlewareBehaviour.AdminAndExportRateLimited")]
public sealed class AdminAndExportRateLimitedCollection : ICollectionFixture<AdminAndExportRateLimitedFixture>;

[CollectionDefinition("MiddlewareBehaviour.UnconfiguredForwardedHeaders")]
public sealed class UnconfiguredForwardedHeadersCollection : ICollectionFixture<UnconfiguredForwardedHeadersFixture>;
#pragma warning restore CA1711
