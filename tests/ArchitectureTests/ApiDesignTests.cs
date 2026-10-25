using System.Reflection;
using Microsoft.EntityFrameworkCore;
using ModularMonolith.Shared.Application.Abstractions;

namespace ModularMonolith.ArchitectureTests;

/// <summary>
/// Enforces design rules on API endpoints. Endpoints are the entry point to the system —
/// they must stay thin: receive the request, dispatch to a handler, return the result.
/// Any business or data-access logic in an endpoint bypasses the decorator pipeline.
/// </summary>
public sealed class ApiDesignTests
{
    private static readonly Assembly[] ModuleAssemblies =
    [
        typeof(Modules.Identity.AssemblyReference).Assembly,
        typeof(Modules.Notifications.AssemblyReference).Assembly,
        typeof(Modules.Administration.AssemblyReference).Assembly,
#if (SampleEnabled)
        typeof(Modules.Certificates.AssemblyReference).Assembly,
#endif
#if (IncludePdf)
        typeof(Modules.Files.AssemblyReference).Assembly,
#endif
#if (ExampleModule)
        typeof(Modules.Example.AssemblyReference).Assembly,
#endif
    ];

    private static IEnumerable<Type> AllEndpointTypes() =>
        ModuleAssemblies.SelectMany(a => a.GetTypes())
            .Where(t => !t.IsAbstract && !t.IsInterface
                     && typeof(IEndpoint).IsAssignableFrom(t));

    /// <summary>
    /// Endpoints must never inject a DbContext directly.
    ///
    /// When an endpoint accesses a DbContext directly it bypasses the full decorator pipeline:
    /// logging, validation, and audit decorators never run. It also breaks the layering —
    /// data access belongs in handlers and repositories, not in the HTTP boundary.
    ///
    /// Endpoints may only inject ICommandHandler&lt;,&gt; and IQueryHandler&lt;,&gt;.
    /// </summary>
    [Fact]
    public void Endpoints_ShouldNotInjectDbContext()
    {
        var violations = AllEndpointTypes()
            .SelectMany(endpointType =>
                endpointType.GetConstructors()
                    .SelectMany(ctor => ctor.GetParameters())
                    .Where(param => IsDbContextType(param.ParameterType))
                    .Select(_ => endpointType.FullName!))
            .Distinct()
            .ToList();

        Assert.True(violations.Count == 0,
            $"Endpoints must not inject DbContext. " +
            $"Use ICommandHandler<,> or IQueryHandler<,> instead — they go through the decorator pipeline. " +
            $"Violations: {string.Join(", ", violations)}");
    }

    /// <summary>
    /// Endpoints must not inject domain repositories or services directly.
    /// All operations must go through the handler pipeline so cross-cutting concerns
    /// (logging, validation, audit) are consistently applied.
    /// </summary>
    [Fact]
    public void Endpoints_ShouldNotInjectRepositoriesOrDomainServices()
    {
        var violations = AllEndpointTypes()
            .SelectMany(endpointType =>
                endpointType.GetConstructors()
                    .SelectMany(ctor => ctor.GetParameters())
                    .Where(param =>
                        param.ParameterType.Name.EndsWith("Repository", StringComparison.Ordinal) ||
                        (param.ParameterType.Name.EndsWith("Service", StringComparison.Ordinal) &&
                         !IsAllowedEndpointDependency(param.ParameterType)))
                    .Select(_ => endpointType.FullName!))
            .Distinct()
            .ToList();

        Assert.True(violations.Count == 0,
            $"Endpoints must not inject repositories or domain services directly. " +
            $"Route through ICommandHandler<,> or IQueryHandler<,>. " +
            $"Violations: {string.Join(", ", violations)}");
    }

    private static bool IsDbContextType(Type type)
    {
        // Walk the inheritance chain to catch both DbContext and any module-specific subclass
        var current = type;
        while (current is not null && current != typeof(object))
        {
            if (current == typeof(DbContext)) return true;
            current = current.BaseType;
        }

        return type.Name.EndsWith("DbContext", StringComparison.Ordinal);
    }

    private static bool IsAllowedEndpointDependency(Type type)
    {
        // IFeatureManager, ILogger, etc. are infrastructure — not domain services
        var allowedSuffixes = new[] { "FeatureManager", "Logger", "Configuration", "Options" };
        return allowedSuffixes.Any(s => type.Name.EndsWith(s, StringComparison.Ordinal));
    }
}
