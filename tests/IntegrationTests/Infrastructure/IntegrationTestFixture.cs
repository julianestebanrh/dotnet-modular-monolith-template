using Hangfire;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;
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
    // Several hosts and Hangfire servers share this server; the default max_connections (100) intermittently
    // produced 53300 "too many clients" once the outage, rehearsal and shutdown tests were added.
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:17-alpine")
        .WithCommand("-c", "max_connections=300")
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
                        // Retry on the next pass with the historical three-attempt budget, so tests can drive retries
                        // pass by pass. Backoff itself is covered by OutboxRetryBackoffTests with explicit options.
                        ["Outbox:RetryBaseDelaySeconds"] = "0",
                        ["Outbox:MaxRetries"] = "3",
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

    // These names can only originate in this fixture's throwaway PostgreSQL container.
    // Retained until container teardown; never connect rehearsal tooling to an operator database.
    private readonly HashSet<string> _rehearsalDatabases = [];

    public async Task<string> CreateRehearsalDatabaseAsync()
    {
        var name = $"rehearsal_{Guid.NewGuid():N}";
        await using var connection = new NpgsqlConnection(_postgres.GetConnectionString());
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"CREATE DATABASE \"{name}\"";
        await command.ExecuteNonQueryAsync();
        _rehearsalDatabases.Add(name);
        return new NpgsqlConnectionStringBuilder(_postgres.GetConnectionString()) { Database = name }.ConnectionString;
    }

    public WebApplicationFactory<Program> CreateRehearsalFactory(string connection, params IInterceptor[] interceptors)
    {
        ValidateRehearsalConnection(connection);
        return Factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, cfg) => cfg.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:appdb"] = connection,
                ["ConnectionStrings:Database"] = connection,
                // Never read local developer admin credentials or seed a real account.
                ["DevAdmin:Email"] = null,
                ["DevAdmin:Password"] = null
            }));
            builder.ConfigureTestServices(services =>
            {
                services.ConfigureDbContext<SharedAuditDbContext>(options => options.AddInterceptors(interceptors));
                services.ConfigureDbContext<IdentityModuleDbContext>(options => options.AddInterceptors(interceptors));
            });
        });
    }

    public async Task DumpRestoreRehearsalAsync(string source, string target)
    {
        var sourceName = ValidateRehearsalConnection(source);
        var targetName = ValidateRehearsalConnection(target);
        sourceName.Should().NotBe(targetName);
        var username = new NpgsqlConnectionStringBuilder(_postgres.GetConnectionString()).Username!;
        var archive = $"/tmp/{sourceName}.dump";
        // ExecAsync is Docker exec, with argv (no shell interpolation). Archive stays inside
        // the disposable container and is removed by Testcontainers container teardown.
        var dump = await _postgres.ExecAsync(["pg_dump", "-U", username, "-d", sourceName, "-Fc", "-f", archive]);
        dump.ExitCode.Should().Be(0, "pg_dump of the isolated source must succeed");
        var restore = await _postgres.ExecAsync(["pg_restore", "-U", username, "-d", targetName, "--exit-on-error", archive]);
        restore.ExitCode.Should().Be(0, "pg_restore into the new isolated target must succeed");
    }

    private string ValidateRehearsalConnection(string connection)
    {
        var candidate = new NpgsqlConnectionStringBuilder(connection);
        var expected = new NpgsqlConnectionStringBuilder(_postgres.GetConnectionString());
        var name = candidate.Database!;
        if (!_rehearsalDatabases.Contains(name))
            throw new ArgumentException("Only fixture-created rehearsal databases are allowed.", nameof(connection));
        candidate.Database = expected.Database;
        if (candidate.ConnectionString != expected.ConnectionString)
            throw new ArgumentException("Only the fixture container is allowed.", nameof(connection));
        return name;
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
