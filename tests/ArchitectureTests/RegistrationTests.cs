using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ModularMonolith.Modules.Identity;
using ModularMonolith.Modules.Identity.Infrastructure.Auth;
using ModularMonolith.Modules.Notifications;
using ModularMonolith.Modules.Administration;
#if (SampleEnabled)
using ModularMonolith.Modules.Certificates;
#endif
#if (IncludePdf)
using ModularMonolith.Modules.Files;
#endif
#if (ExampleModule)
using ModularMonolith.Modules.Example;
#endif
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Application.Ports;
using ModularMonolith.Shared.Infrastructure.Extensions;
using ModularMonolith.Shared.Infrastructure.Outbox;

namespace ModularMonolith.ArchitectureTests;

/// <summary>
/// Verifies DI registration correctness — lifetime mistakes (Scoped vs Singleton)
/// cause silent production bugs that only surface under load or in multi-request scenarios.
/// These tests catch them at build time.
/// </summary>
public sealed class RegistrationTests
{
    private static ServiceProvider BuildMinimalServiceProvider()
    {
        var services = new ServiceCollection();

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:appdb"] = "Host=localhost;Database=reg_test;Username=sa;Password=sa",
                ["ConnectionStrings:Database"] = "Host=localhost;Database=reg_test;Username=sa;Password=sa",
                ["ConnectionStrings:Cache"] = "localhost:6379",
                ["JwtSettings:Secret"] = "reg-test-secret-key-minimum-32-chars-long!!",
                ["JwtSettings:Issuer"] = "ModularMonolith",
                ["JwtSettings:Audience"] = "ModularMonolith",
                ["SmtpSettings:Host"] = "localhost",
                ["SmtpSettings:Port"] = "25",
                ["SmtpSettings:FromEmail"] = "test@localhost",
#if (IncludePdf)
                ["Storage:Provider"] = "Local",
#endif
            })
            .Build();

        services.AddLogging();
        services.AddSingleton<IConfiguration>(config);
        services.AddOutboxProcessor();
        services.AddHttpContextAccessor();

        services.AddCacheInfrastructure(config);
        services.AddIdentityModule(config);
        services.AddNotificationsModule(config);
        services.AddAdministrationModule();
#if (SampleEnabled)
        services.AddCertificatesModule(config);
#endif
#if (IncludePdf)
        services.AddFilesModule(config);
#endif
#if (ExampleModule)
        services.AddExampleModule(config);
#endif

        return services.BuildServiceProvider();
    }

    /// <summary>
    /// ICacheService MUST be Singleton. IdempotencyKeyMiddleware resolves it from the root
    /// DI scope at middleware construction time. A Scoped or Transient registration causes
    /// a silent ObjectDisposedException or incorrect cache behavior under concurrent requests.
    /// </summary>
    [Fact]
    public void ICacheService_MustBeRegisteredAsSingleton()
    {
        var services = new ServiceCollection();
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Cache"] = "localhost:6379",
            })
            .Build();

        services.AddCacheInfrastructure(config);

        var descriptor = services.FirstOrDefault(d => d.ServiceType == typeof(ICacheService));

        Assert.NotNull(descriptor);
        Assert.True(descriptor.Lifetime == ServiceLifetime.Singleton,
            "ICacheService must be Singleton. " +
            "IdempotencyKeyMiddleware resolves it from the root scope. " +
            "If Scoped, concurrent requests will share a disposed instance.");
    }

    [Fact]
    public void TokenRevocation_MustUseStrictUnkeyedCache_NotBestEffortSingleton()
    {
        using var provider = BuildMinimalServiceProvider();
        var strict = provider.GetRequiredService<ICacheService>();
        var bestEffort = provider.GetRequiredKeyedService<ICacheService>(CacheServiceKeys.BestEffort);
        Assert.Equal("RedisCacheService", strict.GetType().Name);
        Assert.Equal("BestEffortCacheService", bestEffort.GetType().Name);
        Assert.NotSame(strict, bestEffort);
        using var scope = provider.CreateScope();
        Assert.Same(bestEffort, scope.ServiceProvider.GetRequiredKeyedService<ICacheService>(CacheServiceKeys.BestEffort));
        Assert.Same(strict, scope.ServiceProvider.GetRequiredService<ICacheService>());

        var revocation = provider.GetRequiredService<ITokenRevocationService>();
        var cacheParameter = revocation.GetType().GetConstructors().Single().GetParameters()
            .Single(p => p.ParameterType == typeof(ICacheService));
        Assert.DoesNotContain(cacheParameter.GetCustomAttributes(false), a => a is FromKeyedServicesAttribute);
        var capturedCache = revocation.GetType().GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            .Single(f => f.FieldType == typeof(ICacheService)).GetValue(revocation);
        Assert.Same(strict, capturedCache);
    }

    /// <summary>
    /// IOutboxContext registrations must be Scoped — they wrap DbContext which is Scoped.
    /// A Singleton IOutboxContext would hold an open DB connection across ALL requests.
    /// </summary>
    [Fact]
    public void IOutboxContext_MustBeRegisteredAsScoped()
    {
        var sp = BuildMinimalServiceProvider();

        var descriptors = sp.GetType()
            .GetProperty("RootProvider", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
            ?.GetValue(sp);

        // Use ServiceCollection directly for lifetime inspection
        var services = new ServiceCollection();
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:appdb"] = "Host=localhost;Database=test;Username=sa;Password=sa",
                ["ConnectionStrings:Database"] = "Host=localhost;Database=test;Username=sa;Password=sa",
#if (IncludePdf)
                ["Storage:Provider"] = "Local",
#endif
                ["JwtSettings:Secret"] = "test-secret-key-minimum-32-chars-long!!",
                ["JwtSettings:Issuer"] = "ModularMonolith",
                ["JwtSettings:Audience"] = "ModularMonolith",
            })
            .Build();

        services.AddLogging();
        services.AddSingleton<IConfiguration>(config);
        services.AddOutboxProcessor();
        services.AddHttpContextAccessor();
        services.AddIdentityModule(config);
#if (SampleEnabled)
        services.AddCertificatesModule(config);
#endif
#if (IncludePdf)
        services.AddFilesModule(config);
#endif
#if (ExampleModule)
        services.AddExampleModule(config);
#endif

        var outboxDescriptors = services
            .Where(d => d.ServiceType == typeof(IOutboxContext))
            .ToList();

        Assert.True(outboxDescriptors.Count >= 1,
            "At least one IOutboxContext must be registered.");

        var wrongLifetime = outboxDescriptors
            .Where(d => d.Lifetime != ServiceLifetime.Scoped)
            .Select(d => d.ImplementationType?.Name ?? d.ServiceType.Name)
            .ToList();

        Assert.True(wrongLifetime.Count == 0,
            $"All IOutboxContext registrations must be Scoped (they wrap DbContext). " +
            $"Wrong lifetime: {string.Join(", ", wrongLifetime)}");
    }

    /// <summary>
    /// ICurrentUser must be Scoped — it reads from HttpContext which is per-request.
    /// A Singleton ICurrentUser would bleed one user's identity into another user's request.
    /// </summary>
    [Fact]
    public void ICurrentUser_MustBeRegisteredAsScoped()
    {
        var services = new ServiceCollection();
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:appdb"] = "Host=localhost;Database=test;Username=sa;Password=sa",
                ["JwtSettings:Secret"] = "test-secret-key-minimum-32-chars-long!!",
                ["JwtSettings:Issuer"] = "ModularMonolith",
                ["JwtSettings:Audience"] = "ModularMonolith",
            })
            .Build();

        services.AddLogging();
        services.AddSingleton<IConfiguration>(config);
        services.AddOutboxProcessor();
        services.AddHttpContextAccessor();
        services.AddIdentityModule(config);

        var descriptor = services.FirstOrDefault(d => d.ServiceType == typeof(ICurrentUser));

        Assert.NotNull(descriptor);
        Assert.True(descriptor.Lifetime == ServiceLifetime.Scoped,
            "ICurrentUser must be Scoped. " +
            "It reads from HttpContext which is per-request. " +
            "A Singleton would expose one user's identity to another user's request.");
    }
}
