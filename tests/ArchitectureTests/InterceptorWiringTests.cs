using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ModularMonolith.Modules.Identity;
using ModularMonolith.Modules.Identity.Infrastructure.Persistence;
#if (SampleEnabled)
using ModularMonolith.Modules.Certificates;
using ModularMonolith.Modules.Certificates.Infrastructure.Persistence;
#endif
#if (IncludePdf)
using ModularMonolith.Modules.Files;
using ModularMonolith.Modules.Files.Infrastructure.Persistence;
#endif
#if (ExampleModule)
using ModularMonolith.Modules.Example;
using ModularMonolith.Modules.Example.Infrastructure.Persistence;
#endif
using ModularMonolith.Shared.Infrastructure.Outbox;
using ModularMonolith.Shared.Infrastructure.Extensions;

namespace ModularMonolith.ArchitectureTests;

/// <summary>
/// Verifies that ConvertDomainEventsToOutboxMessagesInterceptor is wired via
/// DbContextOptionsBuilder.AddInterceptors() — not via OnConfiguring().
///
/// If an IOutboxContext producer is added to the DI container but the interceptor
/// is NOT in its DbContextOptions, domain events are silently swallowed:
/// SaveChanges completes, the aggregate updates, but no OutboxMessage is written.
/// The bug is invisible in unit tests and only surfaces as missing side-effects in prod.
///
/// Gotchas covered: #2 (interceptor not wired via DI) and #20 (new module missing AddInterceptors).
/// </summary>
public sealed class InterceptorWiringTests
{
    private static ServiceProvider BuildMinimalServiceProvider()
    {
        var services = new ServiceCollection();

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:appdb"] = "Host=localhost;Database=interceptor_test;Username=sa;Password=sa",
                ["ConnectionStrings:Database"] = "Host=localhost;Database=interceptor_test;Username=sa;Password=sa",
                ["JwtSettings:Secret"] = "interceptor-test-secret-key-minimum-32-chars!!",
                ["JwtSettings:Issuer"] = "ModularMonolith",
                ["JwtSettings:Audience"] = "ModularMonolith",
#if (IncludePdf)
                ["Storage:Provider"] = "Local",
#endif
            })
            .Build();

        services.AddLogging();
        services.AddHttpContextAccessor();
        services.AddSingleton<IConfiguration>(config);
        services.AddOutboxProcessor();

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

        return services.BuildServiceProvider();
    }

    private static IEnumerable<IInterceptor> GetInterceptors<TContext>(IServiceProvider sp)
        where TContext : DbContext
    {
        var options = sp.GetRequiredService<DbContextOptions<TContext>>();
        var coreExt = options.Extensions.OfType<CoreOptionsExtension>().FirstOrDefault();
        return coreExt?.Interceptors ?? [];
    }

    [Fact]
    public void IdentityModuleDbContext_MustHaveOutboxInterceptor()
    {
        var sp = BuildMinimalServiceProvider();
        var interceptors = GetInterceptors<IdentityModuleDbContext>(sp);

        interceptors.Should().Contain(
            i => i is ConvertDomainEventsToOutboxMessagesInterceptor,
            because: "IdentityModuleDbContext is an IOutboxContext producer. " +
                     "Without this interceptor, domain events are never written to outbox_messages. " +
                     "Wire it via options.AddInterceptors(sp.GetRequiredService<ConvertDomainEventsToOutboxMessagesInterceptor>()).");
    }

#if (ExampleModule)
    [Fact]
    public void ExampleModuleDbContext_MustHaveOutboxInterceptor()
    {
        var sp = BuildMinimalServiceProvider();
        var interceptors = GetInterceptors<ExampleModuleDbContext>(sp);

        interceptors.Should().Contain(
            i => i is ConvertDomainEventsToOutboxMessagesInterceptor,
            because: "ExampleModuleDbContext is an IOutboxContext producer. " +
                     "Without this interceptor, domain events are never written to outbox_messages. " +
                     "Wire it via options.AddInterceptors(sp.GetRequiredService<ConvertDomainEventsToOutboxMessagesInterceptor>()).");
    }
#endif

    /// <summary>
    /// Every new module that implements IOutboxContext MUST also have the interceptor in its
    /// DbContextOptions. This test enforces that the count of IOutboxContext registrations
    /// matches the count of DbContextOptions<T> that contain the interceptor.
    ///
    /// Add a case to GetInterceptors<TNewModuleDbContext> above when adding a new module.
    /// </summary>
    [Fact]
    public void AllOutboxContextProducers_MustHaveInterceptorWired()
    {
        var sp = BuildMinimalServiceProvider();
        using var scope = sp.CreateScope();

        var outboxContextCount = scope.ServiceProvider
            .GetServices<IOutboxContext>()
            .Count();

        // Collect all module DbContextOptions that contain the interceptor
        var wiredCount = 0;
#if (SampleEnabled)
        var certificateInterceptors = GetInterceptors<CertificatesModuleDbContext>(sp);
        if (certificateInterceptors.Any(i => i is ConvertDomainEventsToOutboxMessagesInterceptor))
            wiredCount++;
#endif

        var identityInterceptors = GetInterceptors<IdentityModuleDbContext>(sp);
        if (identityInterceptors.Any(i => i is ConvertDomainEventsToOutboxMessagesInterceptor))
            wiredCount++;

#if (ExampleModule)
        var exampleInterceptors = GetInterceptors<ExampleModuleDbContext>(sp);
        if (exampleInterceptors.Any(i => i is ConvertDomainEventsToOutboxMessagesInterceptor))
            wiredCount++;
#endif

#if (IncludePdf)
        var filesInterceptors = GetInterceptors<FilesModuleDbContext>(sp);
        if (filesInterceptors.Any(i => i is ConvertDomainEventsToOutboxMessagesInterceptor))
            wiredCount++;
#endif

        wiredCount.Should().Be(outboxContextCount,
            because: $"Every IOutboxContext producer ({outboxContextCount} registered) must have " +
                     $"ConvertDomainEventsToOutboxMessagesInterceptor in its DbContextOptions. " +
                     $"Only {wiredCount} are correctly wired. " +
                     $"When adding a new module, add it to both this test and InterceptorWiringTests.");
    }
}
