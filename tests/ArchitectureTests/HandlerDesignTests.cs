using System.Reflection;
using Microsoft.Extensions.Configuration;
using ModularMonolith.Shared.Application.Abstractions;

namespace ModularMonolith.ArchitectureTests;

/// <summary>
/// Enforces design rules on commands, queries, and handlers that prevent common
/// architectural mistakes before they reach production.
/// </summary>
public sealed class HandlerDesignTests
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

    private static IEnumerable<Type> AllCommandTypes() =>
        ModuleAssemblies.SelectMany(a => a.GetTypes())
            .Where(t => !t.IsAbstract && !t.IsInterface &&
                        t.GetInterfaces().Any(i =>
                            i.IsGenericType &&
                            i.GetGenericTypeDefinition() == typeof(ICommand<>)));

    private static IEnumerable<Type> AllQueryTypes() =>
        ModuleAssemblies.SelectMany(a => a.GetTypes())
            .Where(t => !t.IsAbstract && !t.IsInterface &&
                        t.GetInterfaces().Any(i =>
                            i.IsGenericType &&
                            i.GetGenericTypeDefinition() == typeof(IQuery<>)));

    private static IEnumerable<Type> AllHandlerTypes() =>
        ModuleAssemblies.SelectMany(a => a.GetTypes())
            .Where(t => !t.IsAbstract && !t.IsInterface &&
                        t.GetInterfaces().Any(i =>
                            i.IsGenericType && (
                                i.GetGenericTypeDefinition() == typeof(ICommandHandler<,>) ||
                                i.GetGenericTypeDefinition() == typeof(IQueryHandler<,>))));

    /// <summary>
    /// UserId must never be passed in a command. It is resolved automatically from
    /// ICurrentUser and set by SaveChangesAsync on IUserOwned entities.
    /// Passing UserId in a command is a security risk (user could spoof another user's ID).
    /// </summary>
    [Fact]
    public void Commands_ShouldNotHaveUserIdProperty()
    {
        var violations = AllCommandTypes()
            .Where(t => t.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Any(p => p.Name.Equals("UserId", StringComparison.OrdinalIgnoreCase) ||
                          p.Name.Equals("CurrentUserId", StringComparison.OrdinalIgnoreCase) ||
                          p.Name.Equals("OwnerId", StringComparison.OrdinalIgnoreCase)))
            .Select(t => t.FullName!)
            .ToList();

        Assert.True(violations.Count == 0,
            $"Commands must NOT contain UserId/OwnerId. " +
            $"Use ICurrentUser in the handler instead. Violations: {string.Join(", ", violations)}");
    }

    /// <summary>
    /// Commands should be sealed records — immutable value objects describing intent.
    /// A mutable command is a mutation hazard in async pipelines.
    /// </summary>
    [Fact]
    public void Commands_ShouldBeSealed()
    {
        var violations = AllCommandTypes()
            .Where(t => !t.IsSealed)
            .Select(t => t.FullName!)
            .ToList();

        Assert.True(violations.Count == 0,
            $"Commands must be sealed. Violations: {string.Join(", ", violations)}");
    }

    /// <summary>
    /// Queries should be sealed records — immutable.
    /// </summary>
    [Fact]
    public void Queries_ShouldBeSealed()
    {
        var violations = AllQueryTypes()
            .Where(t => !t.IsSealed)
            .Select(t => t.FullName!)
            .ToList();

        Assert.True(violations.Count == 0,
            $"Queries must be sealed. Violations: {string.Join(", ", violations)}");
    }

    /// <summary>
    /// Handlers must never inject other ICommandHandler or IQueryHandler implementations.
    /// Cross-handler calls create hidden coupling and make pipelines non-composable.
    /// Shared logic belongs in domain services or the domain model itself.
    /// </summary>
    [Fact]
    public void Handlers_ShouldNotInjectOtherHandlers()
    {
        var handlerInterfaceDefs = new[]
        {
            typeof(ICommandHandler<,>),
            typeof(IQueryHandler<,>)
        };

        var violations = AllHandlerTypes()
            .SelectMany(handlerType =>
                handlerType.GetConstructors()
                    .SelectMany(ctor => ctor.GetParameters())
                    .Where(param =>
                        param.ParameterType.IsGenericType &&
                        handlerInterfaceDefs.Contains(param.ParameterType.GetGenericTypeDefinition()))
                    .Select(_ => handlerType.FullName!))
            .Distinct()
            .ToList();

        Assert.True(violations.Count == 0,
            $"Handlers must NOT inject other handlers. " +
            $"Extract shared logic to a domain service or the aggregate. " +
            $"Violations: {string.Join(", ", violations)}");
    }

    /// <summary>
    /// A type must not implement both ICommand&lt;T&gt; and IQuery&lt;T&gt;.
    /// Commands change state. Queries return data. Mixing them violates CQS and makes
    /// the decorator pipeline ambiguous — validation, audit, and logging decorators
    /// apply to commands only. A type that is both bypasses all of those.
    /// </summary>
    [Fact]
    public void NoType_ShouldImplementBothICommandAndIQuery()
    {
        var commandDef = typeof(ICommand<>);
        var queryDef = typeof(IQuery<>);

        var violations = ModuleAssemblies
            .SelectMany(a => a.GetTypes())
            .Where(t => !t.IsAbstract && !t.IsInterface)
            .Where(t =>
            {
                var interfaces = t.GetInterfaces();
                var isCommand = interfaces.Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == commandDef);
                var isQuery = interfaces.Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == queryDef);
                return isCommand && isQuery;
            })
            .Select(t => t.FullName!)
            .ToList();

        Assert.True(violations.Count == 0,
            $"A type must not be both a command and a query. " +
            $"Commands change state, queries return data — never both. " +
            $"Violations: {string.Join(", ", violations)}");
    }

    /// <summary>
    /// Handlers must use typed options (IOptions&lt;T&gt; + ValidateOnStart) rather than IConfiguration.
    /// IConfiguration bypasses startup validation and leaks raw key-string access throughout handlers.
    /// </summary>
    [Fact]
    public void Handlers_ShouldNotInjectIConfiguration()
    {
        var violations = AllHandlerTypes()
            .SelectMany(handlerType =>
                handlerType.GetConstructors()
                    .SelectMany(ctor => ctor.GetParameters())
                    .Where(param => param.ParameterType == typeof(IConfiguration))
                    .Select(_ => handlerType.FullName!))
            .Distinct()
            .ToList();

        Assert.True(violations.Count == 0,
            $"Handlers must NOT inject IConfiguration. " +
            $"Use typed options (IOptions<T> + ValidateOnStart) instead. " +
            $"Violations: {string.Join(", ", violations)}");
    }

    /// <summary>
    /// Business logic — invariant enforcement, state transitions — belongs in the domain model.
    /// FluentValidation validators handle only input format validation (required fields,
    /// max lengths, regex). Domain rules go in aggregate methods that return ErrorOr<T>.
    /// </summary>
    [Fact]
    public void Validators_ShouldOnlyValidateInputFormat_NotDomainRules()
    {
        // Enforced by convention: validators must NOT inject domain repositories or services.
        // If a validator injects IRepository or IXxxService, it is doing domain work.
        var repositoryOrServiceSuffix = new[] { "Repository", "Service", "DbContext" };

        var violations = ModuleAssemblies
            .SelectMany(a => a.GetTypes())
            .Where(t => !t.IsAbstract && !t.IsInterface && t.Name.EndsWith("Validator", StringComparison.Ordinal))
            .SelectMany(validatorType =>
                validatorType.GetConstructors()
                    .SelectMany(ctor => ctor.GetParameters())
                    .Where(param => repositoryOrServiceSuffix.Any(suffix =>
                        param.ParameterType.Name.EndsWith(suffix, StringComparison.Ordinal)))
                    .Select(_ => validatorType.FullName!))
            .Distinct()
            .ToList();

        Assert.True(violations.Count == 0,
            $"Validators must not inject repositories or services. " +
            $"Domain rules belong in aggregate methods. " +
            $"Violations: {string.Join(", ", violations)}");
    }
}
