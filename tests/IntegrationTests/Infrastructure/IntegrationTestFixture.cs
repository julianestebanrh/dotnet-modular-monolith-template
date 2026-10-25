using Hangfire;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.FeatureManagement;
using ModularMonolith.Modules.Identity.Infrastructure.Auth;
using ModularMonolith.Modules.Identity.Infrastructure.Persistence;
using ModularMonolith.Modules.Identity.Infrastructure.Seeders;
using ModularMonolith.Shared.Infrastructure.Auditing;
#if (SampleEnabled)
using ModularMonolith.Modules.Certificates.Infrastructure.Persistence;
#endif
#if (ExampleModule)
using ModularMonolith.Modules.Example.Infrastructure.Persistence;
#endif
using ModularMonolith.Modules.Notifications.Application;
using Testcontainers.PostgreSql;
using Testcontainers.Redis;

namespace ModularMonolith.IntegrationTests.Infrastructure;

public sealed class IntegrationTestFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:17-alpine")
        .Build();

    private readonly RedisContainer _redis = new RedisBuilder("redis:7-alpine")
        .Build();

    public HttpClient Client { get; private set; } = null!;
    public WebApplicationFactory<Program> Factory { get; private set; } = null!;

    private FakeEmailSender _emailSender = null!;

    /// <summary>All emails sent since the last Clear() or fixture initialization.</summary>
    public IReadOnlyList<SentEmail> SentEmails => _emailSender.SentEmails;

    /// <summary>Clears all captured emails (use between test setup steps if needed).</summary>
    public void ClearEmails() => _emailSender.Clear();

    public async Task InitializeAsync()
    {
        await Task.WhenAll(_postgres.StartAsync(), _redis.StartAsync());

        _emailSender = new FakeEmailSender();

        Factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.ConfigureServices(services => services.AddSingleton<Serilog.Core.ILogEventSink>(ServerErrors));
                builder.ConfigureAppConfiguration((_, cfg) =>
                {
                    cfg.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        // Identity + SharedAuditDbContext + Hangfire use "appdb"
                        ["ConnectionStrings:appdb"] = _postgres.GetConnectionString(),
                        // ExampleModule uses "Database"
                        ["ConnectionStrings:Database"] = _postgres.GetConnectionString(),
                        // CacheServiceExtensions uses "redis"
                        ["ConnectionStrings:redis"] = _redis.GetConnectionString(),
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
                    // Only dedicated PDF contracts contact Gotenberg; keep all other readiness checks intact.
                    services.RemoveGotenbergReadinessCheck();
                    // Keep the heartbeat for the real Hangfire health check, but do not execute
                    // default-queue jobs: Outbox/pipeline tests drive those explicitly.
                    services.Configure<BackgroundJobServerOptions>(options => options.Queues = ["integration-idle"]);
#endif
                    // Replace SmtpEmailSender with a deterministic in-memory fake
                    var emailDescriptor = services.FirstOrDefault(
                        d => d.ServiceType == typeof(IEmailSender));
                    if (emailDescriptor is not null)
                        services.Remove(emailDescriptor);

                    services.AddSingleton<IEmailSender>(_emailSender);

                    // Replace IFeatureManager so tests can control feature flags
                    var fmDescriptor = services.FirstOrDefault(
                        d => d.ServiceType == typeof(IFeatureManager));
                    if (fmDescriptor is not null)
                        services.Remove(fmDescriptor);

                    services.AddSingleton<IFeatureManager>(new FakeFeatureManager());
                });
            });

        Client = Factory.CreateClient();

        // Run EF migrations before any test touches the database
        await MigrateAsync();
        await SeedAsync();
    }

    private async Task MigrateAsync()
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        var sp = scope.ServiceProvider;

        await sp.GetRequiredService<SharedAuditDbContext>().Database.MigrateAsync();
        await sp.GetRequiredService<IdentityModuleDbContext>().Database.MigrateAsync();
#if (SampleEnabled)
        await sp.GetRequiredService<CertificatesModuleDbContext>().Database.MigrateAsync();
#endif
#if (ExampleModule)
        await sp.GetRequiredService<ExampleModuleDbContext>().Database.MigrateAsync();
#endif
    }

    private async Task SeedAsync()
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        var seeder = scope.ServiceProvider.GetRequiredService<IdentitySeeder>();
        await seeder.SeedAsync();
    }

    /// <summary>Creates a fresh DI scope for direct repository / service access in tests.</summary>
    public IServiceScope CreateScope() => Factory.Services.CreateScope();

    /// <summary>Recent server-side errors, for diagnosing intermittent HTTP 500 responses.</summary>
    public CapturedServerErrorsSink ServerErrors { get; } = new();

    /// <summary>
    /// Generates a signed JWT token for an admin-equivalent user.
    /// Useful for endpoints that require elevated permissions without going through the full auth flow.
    /// </summary>
    public string GenerateAdminToken()
    {
        using var scope = CreateScope();
        var jwtService = scope.ServiceProvider.GetRequiredService<IJwtService>();
        return jwtService.GenerateAccessToken(
            Guid.NewGuid(),
            "admin@test.com",
            ["items:manage", "users:manage"],
            roles: ["Admin"]);
    }

    public async Task DisposeAsync()
    {
        await Factory.DisposeAsync();
        await _postgres.DisposeAsync();
        await _redis.DisposeAsync();
    }
}

#pragma warning disable CA1711 // xUnit requires this exact naming pattern for collection fixtures
[CollectionDefinition("Integration")]
public sealed class IntegrationTestCollection : ICollectionFixture<IntegrationTestFixture>;
#pragma warning restore CA1711
