using System.Reflection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ModularMonolith.Modules.Identity;
using ModularMonolith.Modules.Notifications;
#if (ExampleModule)
using ModularMonolith.Modules.Example;
#endif
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Domain;
using ModularMonolith.Shared.Infrastructure.Inbox;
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
        services.AddSingleton<IConfiguration>(config);
        services.AddOutboxProcessor();
        services.AddHttpContextAccessor();

        // Register Identity (always an IOutboxContext producer)
        services.AddIdentityModule(config);
#if (ExampleModule)
        // Register Example module (IOutboxContext producer when included)
        services.AddExampleModule(config);
#endif

        return services.BuildServiceProvider();
    }

    /// <summary>
    /// Every event in Shared/Contracts must carry [EventTypeName] so the outbox type key
    /// survives class or namespace renames. Without the attribute the stored key is
    /// AssemblyQualifiedName, which dead-letters any in-flight message after a rename.
    /// </summary>
    [Fact]
    public void AllContractEvents_MustHaveEventTypeNameAttribute()
    {
        var contractsAssembly = typeof(Shared.Contracts.Events.UserRegisteredEvent).Assembly;

        var violations = contractsAssembly
            .GetTypes()
            .Where(t => t is { IsAbstract: false, IsInterface: false }
                     && t.Namespace?.EndsWith(".Events", StringComparison.Ordinal) == true)
            .Where(t => t.GetCustomAttribute<EventTypeNameAttribute>() is null)
            .Select(t => t.Name)
            .ToList();

        violations.Should().BeEmpty(
            because: "all contract events must carry [EventTypeName(\"module.noun\")] to survive " +
                     "class renames without dead-lettering in-flight outbox messages");
    }

    /// <summary>
    /// Every IEventHandler&lt;T&gt; implementation must carry [InboxHandlerKey] so the inbox
    /// deduplication key is stable across class and namespace renames. Without the attribute,
    /// renaming a handler invalidates its existing inbox records causing a one-time re-dispatch.
    /// </summary>
    [Fact]
    public void AllEventHandlers_MustHaveInboxHandlerKeyAttribute()
    {
        var moduleAssemblies = new List<Assembly>
        {
            typeof(Modules.Notifications.AssemblyReference).Assembly,
#if (ExampleModule)
            typeof(Modules.Example.AssemblyReference).Assembly,
#endif
        };

        var eventHandlerInterface = typeof(IEventHandler<>);

        var violations = moduleAssemblies
            .SelectMany(a => a.GetTypes())
            .Where(t => t is { IsClass: true, IsAbstract: false }
                     && t.GetInterfaces().Any(i =>
                         i.IsGenericType &&
                         i.GetGenericTypeDefinition() == eventHandlerInterface))
            .Where(t => t.GetCustomAttribute<InboxHandlerKeyAttribute>() is null)
            .Select(t => t.FullName!)
            .ToList();

        violations.Should().BeEmpty(
            because: "all IEventHandler<T> implementations must carry [InboxHandlerKey(\"module.noun.handler\")] " +
                     "to keep inbox deduplication stable across class and namespace renames");
    }

    /// <summary>Inbox keys share one database namespace, even across module assemblies.</summary>
    [Fact]
    public void AllInboxHandlerKeys_MustBeUniqueAcrossAssemblies()
    {
        Assembly[] assemblies =
        [
            typeof(Modules.Identity.AssemblyReference).Assembly,
            typeof(Modules.Notifications.AssemblyReference).Assembly,
            typeof(Modules.Administration.AssemblyReference).Assembly,
#if (ExampleModule)
            typeof(Modules.Example.AssemblyReference).Assembly,
#endif
            typeof(ProcessOutboxMessagesJob).Assembly,
            typeof(IEventHandler<>).Assembly,
            typeof(EventTypeNameAttribute).Assembly,
            typeof(Shared.Contracts.Events.UserRegisteredEvent).Assembly
        ];

        var duplicates = assemblies
            .SelectMany(assembly => assembly.GetTypes())
            .Select(type => new { Type = type, Key = type.GetCustomAttribute<InboxHandlerKeyAttribute>()?.Key })
            .Where(handler => handler.Key is not null)
            .GroupBy(handler => handler.Key!, StringComparer.Ordinal)
            .Where(group => group.Count() > 1)
            .Select(group => $"{group.Key}: {string.Join(", ", group.Select(handler => handler.Type.FullName))}")
            .ToList();

        duplicates.Should().BeEmpty(
            because: "[InboxHandlerKey] values must be globally unique across production assemblies " +
                     "so one handler cannot suppress another handler's delivery");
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
