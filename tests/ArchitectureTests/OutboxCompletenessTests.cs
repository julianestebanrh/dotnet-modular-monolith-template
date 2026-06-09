using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ModularMonolith.Modules.Identity;
#if (ExampleModule)
using ModularMonolith.Modules.Example;
#endif
using ModularMonolith.Shared.Infrastructure.Outbox;
using ModularMonolith.Shared.Infrastructure.Extensions;

namespace ModularMonolith.ArchitectureTests;

/// <summary>
/// Verifies that all IOutboxContext producers are registered in the DI container.
/// Notifications is a CONSUMER — it handles events via IEventHandler, not a producer — explicitly
/// excluded from this count.
///
/// Uses a minimal service collection that mirrors module registrations without booting the full
/// WebApplicationFactory (which requires a live database connection).
/// </summary>
public sealed class OutboxCompletenessTests
{
    private static ServiceProvider BuildMinimalServiceProvider()
    {
        var services = new ServiceCollection();

        // Provide minimal configuration — modules only need the connection strings to register DbContexts
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:appdb"] = "Host=localhost;Database=arch_test;Username=sa;Password=sa",
                ["ConnectionStrings:Database"] = "Host=localhost;Database=arch_test;Username=sa;Password=sa",
                ["ConnectionStrings:redis"] = "localhost:6379",
                ["JwtSettings:Secret"] = "arch-test-secret-key-minimum-32-chars-long!!",
                ["JwtSettings:Issuer"] = "ModularMonolith",
                ["JwtSettings:Audience"] = "ModularMonolith",
            })
            .Build();

        // Add only the required cross-cutting infrastructure
        services.AddLogging();
        services.AddSingleton<ConvertDomainEventsToOutboxMessagesInterceptor>();
        services.AddHttpContextAccessor();

        // Register Identity (always an IOutboxContext producer)
        services.AddIdentityModule(config);
#if (ExampleModule)
        // Register Example module (IOutboxContext producer when included)
        services.AddExampleModule(config);
#endif

        return services.BuildServiceProvider();
    }

    [Fact]
    public void AllIOutboxContextImplementations_ShouldBeRegisteredInDI()
    {
        var sp = BuildMinimalServiceProvider();

        // Resolve registrations (scoped — create scope)
        using var scope = sp.CreateScope();
        var descriptors = scope.ServiceProvider.GetServices<IOutboxContext>().ToList();

#if (ExampleModule)
        // We expect at least 2 producers: IdentityModuleDbContext + ExampleModuleDbContext
        // Notifications is NOT an IOutboxContext producer — it only consumes via IEventHandler<T>
        descriptors.Should().HaveCountGreaterThanOrEqualTo(2,
            because: "IdentityModuleDbContext and ExampleModuleDbContext must both be registered " +
                     "as IOutboxContext. Notifications is a consumer, not a producer.");

        var typeNames = descriptors.Select(c => c.GetType().Name).ToList();
        typeNames.Should().Contain("IdentityModuleDbContext",
            because: "Identity module must participate in the Outbox");
        typeNames.Should().Contain("ExampleModuleDbContext",
            because: "Example module must participate in the Outbox");
#else
        // Without Example module, only Identity is an IOutboxContext producer
        descriptors.Should().HaveCountGreaterThanOrEqualTo(1,
            because: "IdentityModuleDbContext must be registered as IOutboxContext.");

        var typeNames = descriptors.Select(c => c.GetType().Name).ToList();
        typeNames.Should().Contain("IdentityModuleDbContext",
            because: "Identity module must participate in the Outbox");
#endif
    }
}
