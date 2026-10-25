using Microsoft.EntityFrameworkCore;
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
using ModularMonolith.Shared.Infrastructure.Auditing;
using ModularMonolith.Shared.Infrastructure.Extensions;
using ModularMonolith.Shared.Infrastructure.Outbox;

namespace ModularMonolith.ArchitectureTests;

/// <summary>
/// Verifies that every module's UseNpgsql(...) call passes EnableRetryOnFailure() so transient
/// Postgres connection blips (reset, brief unavailability) are retried instead of surfacing as
/// a hard failure to the caller.
///
/// Gotcha covered: #25 (EnableRetryOnFailure missing on a module's DbContext registration).
/// </summary>
public sealed class RetryPolicyTests
{
    private static ServiceProvider BuildMinimalServiceProvider()
    {
        var services = new ServiceCollection();

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:appdb"] = "Host=localhost;Database=retry_policy_test;Username=sa;Password=sa",
                ["ConnectionStrings:Database"] = "Host=localhost;Database=retry_policy_test;Username=sa;Password=sa",
                ["JwtSettings:Secret"] = "retry-policy-test-secret-key-minimum-32-chars!!",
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

        services.AddAuditInfrastructure(config);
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

    private static bool HasRetryPolicy<TContext>(IServiceProvider sp)
        where TContext : DbContext
    {
        var options = sp.GetRequiredService<DbContextOptions<TContext>>();
        var relationalExt = options.Extensions.OfType<RelationalOptionsExtension>().FirstOrDefault();

        // EnableRetryOnFailure() sets ExecutionStrategyFactory to a retrying strategy factory.
        // Without it, the factory is null and EF falls back to the non-retrying default strategy.
        return relationalExt?.ExecutionStrategyFactory is not null;
    }

    [Fact]
    public void SharedAuditDbContext_MustHaveRetryOnFailureEnabled()
    {
        var sp = BuildMinimalServiceProvider();

        HasRetryPolicy<SharedAuditDbContext>(sp).Should().BeTrue(
            because: "SharedAuditDbContext writes on every audited command. Without EnableRetryOnFailure(), " +
                     "a transient Postgres connection blip fails the whole request instead of retrying. " +
                     "Wire it via options.UseNpgsql(connectionString, npgsql => npgsql.EnableRetryOnFailure()).");
    }

    [Fact]
    public void IdentityModuleDbContext_MustHaveRetryOnFailureEnabled()
    {
        var sp = BuildMinimalServiceProvider();

        HasRetryPolicy<IdentityModuleDbContext>(sp).Should().BeTrue(
            because: "IdentityModuleDbContext handles auth-critical writes (login, refresh rotation). " +
                     "Wire EnableRetryOnFailure() the same way as SharedAuditDbContext.");
    }

#if (ExampleModule)
    [Fact]
    public void ExampleModuleDbContext_MustHaveRetryOnFailureEnabled()
    {
        var sp = BuildMinimalServiceProvider();

        HasRetryPolicy<ExampleModuleDbContext>(sp).Should().BeTrue(
            because: "ExampleModuleDbContext should follow the same resiliency pattern as every other module.");
    }
#endif

    /// <summary>
    /// When adding a new module's DbContext, add a case here (and to InterceptorWiringTests)
    /// so the retry policy convention is enforced automatically instead of relying on review.
    /// </summary>
    [Fact]
    public void AllModuleDbContexts_MustHaveRetryOnFailureEnabled()
    {
        var sp = BuildMinimalServiceProvider();

        HasRetryPolicy<SharedAuditDbContext>(sp).Should().BeTrue();
        HasRetryPolicy<IdentityModuleDbContext>(sp).Should().BeTrue();
#if (SampleEnabled)
        HasRetryPolicy<CertificatesModuleDbContext>(sp).Should().BeTrue();
#endif
#if (IncludePdf)
        HasRetryPolicy<FilesModuleDbContext>(sp).Should().BeTrue();
#endif
#if (ExampleModule)
        HasRetryPolicy<ExampleModuleDbContext>(sp).Should().BeTrue();
#endif
    }
}
