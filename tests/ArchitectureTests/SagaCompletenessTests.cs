using System.Reflection;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Infrastructure.Inbox;
using NetArchTest.Rules;

namespace ModularMonolith.ArchitectureTests;

/// <summary>
/// Enforces structural rules for the saga infrastructure:
/// - ISagaHandler&lt;T&gt; must extend IEventHandler&lt;T&gt; (AC-07)
/// - All ISagaHandler&lt;T&gt; implementations must carry [InboxHandlerKey] (AC-14)
/// - Saga infrastructure must not depend on module assemblies (AC-09)
/// - All saga step/compensation events must carry [EventTypeName] — covered by the existing
///   AllContractEvents_MustHaveEventTypeNameAttribute in OutboxCompletenessTests; documented here.
/// </summary>
public sealed class SagaCompletenessTests
{
    // ── AC-07: ISagaHandler<T> must extend IEventHandler<T> ──────────────────

    [Fact]
    public void ISagaHandler_MustExtend_IEventHandler()
    {
        // Type-level assertion — verifies the interface hierarchy at compile-time + runtime
        var sagaHandlerType = typeof(ISagaHandler<>);
        var eventHandlerType = typeof(IEventHandler<>);

        var implementedInterfaces = sagaHandlerType.GetInterfaces();
        var extendsEventHandler = implementedInterfaces.Any(i =>
            i.IsGenericType && i.GetGenericTypeDefinition() == eventHandlerType);

        Assert.True(extendsEventHandler,
            "ISagaHandler<TEvent> must extend IEventHandler<TEvent> so existing dispatchers " +
            "(ProcessOutboxMessagesJob, ProcessSagaOutboxJob) can resolve and invoke saga handlers " +
            "without any changes to the dispatch infrastructure.");
    }

    // ── AC-14 / SC-19: all ISagaHandler<T> implementations must carry [InboxHandlerKey] ──

    [Fact]
    public void AllISagaHandlerImplementations_MustHaveInboxHandlerKeyAttribute()
    {
        // Scan module assemblies where ISagaHandler<T> implementations live
        var moduleAssemblies = new List<Assembly>
        {
            typeof(Modules.Notifications.AssemblyReference).Assembly,
#if (ExampleModule)
            typeof(Modules.Example.AssemblyReference).Assembly,
#endif
        };

        var sagaHandlerInterface = typeof(ISagaHandler<>);

        var violations = moduleAssemblies
            .SelectMany(a => a.GetTypes())
            .Where(t => t is { IsClass: true, IsAbstract: false }
                     && t.GetInterfaces().Any(i =>
                         i.IsGenericType &&
                         i.GetGenericTypeDefinition() == sagaHandlerInterface))
            .Where(t => t.GetCustomAttribute<InboxHandlerKeyAttribute>() is null)
            .Select(t => t.FullName!)
            .ToList();

        violations.Should().BeEmpty(
            because: "all ISagaHandler<T> implementations must carry [InboxHandlerKey(\"module.noun.handler\")] " +
                     "to keep inbox deduplication stable across class and namespace renames (AC-14, SC-19)");
    }

    // ── AC-09: saga infrastructure must not depend on module assemblies ────────

    [Fact]
    public void SagaInfrastructure_MustNotDependOn_ModuleAssemblies()
    {
        // Types in the saga infrastructure namespace must not reference any module-specific code.
        // All compensation flows go through Shared/Contracts events — never direct module service calls.
        var result = Types.InAssembly(typeof(Shared.Infrastructure.Saga.SagaModuleDbContext).Assembly)
            .That()
            .ResideInNamespace("ModularMonolith.Shared.Infrastructure.Saga")
            .ShouldNot()
            .HaveDependencyOnAny(
                "ModularMonolith.Modules.Identity",
                "ModularMonolith.Modules.Example",
                "ModularMonolith.Modules.Notifications",
                "ModularMonolith.Administration")
            .GetResult();

        Assert.True(result.IsSuccessful,
            $"Saga infrastructure types must not depend on module assemblies (AC-09). " +
            $"Violations: {string.Join(", ", result.FailingTypeNames ?? [])}");
    }

    // ── AC-13 / SC-18: saga events must carry [EventTypeName] ─────────────────
    // NOTE: This is fully covered by OutboxCompletenessTests.AllContractEvents_MustHaveEventTypeNameAttribute
    // which scans ALL types in Shared/Contracts (including the 5 saga events added in this change).
    // No duplicate test added here — the global test already enforces SC-18.
    // This comment is intentional documentation that the coverage exists.
}
