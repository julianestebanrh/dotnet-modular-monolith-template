using System.Reflection;
using NetArchTest.Rules;
using ModularMonolith.Shared.Domain;

namespace ModularMonolith.ArchitectureTests;

public sealed class DomainPurityTests
{
    private static readonly Assembly[] DomainAssemblies =
    [
        typeof(Entity<>).Assembly,                                     // Shared.Domain
        typeof(Modules.Identity.AssemblyReference).Assembly,          // Identity domain
#if (SampleEnabled)
        typeof(Modules.Certificates.AssemblyReference).Assembly,
#endif
#if (IncludePdf)
        typeof(Modules.Files.AssemblyReference).Assembly,
#endif
#if (ExampleModule)
        typeof(Modules.Example.AssemblyReference).Assembly,           // Example domain
#endif
    ];

    [Fact]
    public void DomainEntities_ShouldHavePrivateParameterlessConstructor()
    {
        // All Entity<TId> subclasses must have a private parameterless constructor for EF Core
        // materialization while preventing public instantiation outside the static factory method.
        foreach (var assembly in DomainAssemblies)
        {
            var entityTypes = assembly.GetTypes()
                .Where(t => !t.IsAbstract && !t.IsInterface
                         && IsSubclassOfGeneric(t, typeof(Entity<>)))
                .ToList();

            foreach (var type in entityTypes)
            {
                var parameterlessCtor = type.GetConstructor(
                    BindingFlags.NonPublic | BindingFlags.Instance,
                    null,
                    Type.EmptyTypes,
                    null);

                parameterlessCtor.Should().NotBeNull(
                    $"{type.Name} must have a private parameterless constructor for EF Core materialization");
            }
        }
    }

    [Fact]
    public void DomainValueObjects_ShouldBeSealedRecords()
    {
        foreach (var assembly in DomainAssemblies)
        {
            // Value object convention: types in */Domain/ValueObjects/ namespace
            var result = Types.InAssembly(assembly)
                .That()
                .ResideInNamespaceContaining("Domain.ValueObjects")
                .And()
                .AreNotInterfaces()
                .And()
                .AreNotAbstract()
                .Should()
                .BeSealed()
                .GetResult();

            Assert.True(result.IsSuccessful,
                $"[{assembly.GetName().Name}] Value objects not sealed: " +
                $"{string.Join(", ", result.FailingTypeNames ?? [])}");
        }
    }

    /// <summary>
    /// Entities must not have public property setters.
    /// All state transitions must go through aggregate methods — never through direct assignment.
    /// Public setters allow any caller to bypass business rules and invariant checks.
    /// Use private set, init, or private backing fields instead.
    /// Note: ApplicationUser inherits IdentityUser (not Entity&lt;TId&gt;) and is excluded.
    /// </summary>
    [Fact]
    public void DomainEntities_ShouldHaveNoPublicSetters()
    {
        foreach (var assembly in DomainAssemblies)
        {
            var entityTypes = assembly.GetTypes()
                .Where(t => !t.IsAbstract && !t.IsInterface
                         && IsSubclassOfGeneric(t, typeof(Entity<>)))
                .ToList();

            var violations = entityTypes
                .SelectMany(type => type
                    .GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                    .Where(p =>
                    {
                        var setter = p.GetSetMethod(nonPublic: false);
                        return setter is not null && setter.IsPublic;
                    })
                    .Select(p => $"{type.Name}.{p.Name}"))
                .ToList();

            Assert.True(violations.Count == 0,
                $"[{assembly.GetName().Name}] Entity properties must not have public setters. " +
                $"Use aggregate methods to change state. Violations: {string.Join(", ", violations)}");
        }
    }

    /// <summary>
    /// Domain events must be immutable records.
    /// An event that can be mutated after serialization will produce inconsistent
    /// state when the Outbox replays it — the stored JSON and the in-memory object diverge.
    /// </summary>
    [Fact]
    public void DomainEvents_ShouldBeRecords()
    {
        foreach (var assembly in DomainAssemblies)
        {
            var eventTypes = assembly.GetTypes()
                .Where(t => !t.IsAbstract && !t.IsInterface
                         && typeof(IDomainEvent).IsAssignableFrom(t))
                .ToList();

            // Records have a compiler-generated <Clone>$ method
            var violations = eventTypes
                .Where(t => t.GetMethod("<Clone>$") is null)
                .Select(t => t.FullName!)
                .ToList();

            Assert.True(violations.Count == 0,
                $"[{assembly.GetName().Name}] Domain events must be records (immutable). " +
                $"Violations: {string.Join(", ", violations)}");
        }
    }

    /// <summary>
    /// Value objects must be records — not plain classes.
    /// A value object that is a class can be mutated after construction, breaking
    /// value semantics and making it unsafe to use as a dictionary key or in comparisons.
    /// Records enforce immutability and structural equality by default.
    /// </summary>
    [Fact]
    public void DomainValueObjects_ShouldBeRecords()
    {
        foreach (var assembly in DomainAssemblies)
        {
            var valueObjectTypes = assembly.GetTypes()
                .Where(t => !t.IsAbstract && !t.IsInterface && !t.IsEnum
                         && !t.Name.Contains('<')   // exclude compiler-generated types (<>c, <>d, etc.)
                         && t.Namespace?.Contains("Domain.ValueObjects") == true)
                .ToList();

            // Records have a compiler-generated <Clone>$ method
            var violations = valueObjectTypes
                .Where(t => t.GetMethod("<Clone>$") is null)
                .Select(t => t.FullName!)
                .ToList();

            Assert.True(violations.Count == 0,
                $"[{assembly.GetName().Name}] Value objects must be records, not plain classes. " +
                $"Use `sealed record MyId(Guid Value)` with a `.New()` factory. " +
                $"Violations: {string.Join(", ", violations)}");
        }
    }

    /// <summary>
    /// Any concrete domain class that carries a strongly-typed Id property
    /// must inherit from Entity&lt;TId&gt;.
    ///
    /// This ensures it gets: domain event accumulation (RaiseDomainEvent),
    /// equality-by-Id semantics, and the private parameterless EF constructor pattern.
    ///
    /// Detection heuristic: concrete class in a *.Domain* namespace (excluding
    /// ValueObjects, Events, Enums), not a record, and has a property whose type
    /// name ends in "Id" — a strong signal of an entity with a typed identifier.
    ///
    /// ApplicationUser is excluded because it inherits IdentityUser&lt;Guid&gt; (its Id is
    /// of type Guid, not a custom *Id type) and is an ASP.NET Identity constraint.
    /// </summary>
    [Fact]
    public void DomainClasses_WithStronglyTypedId_ShouldInheritEntity()
    {
        var excludedSubNamespaces = new[] { "ValueObjects", "Events", "Enums" };

        foreach (var assembly in DomainAssemblies)
        {
            var entityLikeCandidates = assembly.GetTypes()
                .Where(t =>
                    !t.IsAbstract && !t.IsInterface && !t.IsEnum &&
                    t.GetMethod("<Clone>$") is null &&        // not a record
                    t.Namespace?.Contains("Domain") == true &&
                    !excludedSubNamespaces.Any(sub =>
                        t.Namespace?.Contains(sub) == true) &&
                    t.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                        .Any(p => p.PropertyType.Name.EndsWith("Id", StringComparison.Ordinal) &&
                                  p.PropertyType != typeof(Guid) &&
                                  p.Name == "Id"))
                .ToList();

            var violations = entityLikeCandidates
                .Where(t => !IsSubclassOfGeneric(t, typeof(Entity<>)))
                .Select(t => t.FullName!)
                .ToList();

            Assert.True(violations.Count == 0,
                $"[{assembly.GetName().Name}] Domain classes with a strongly-typed Id must " +
                $"inherit Entity<TId>. This ensures domain event support and Id-based equality. " +
                $"Violations: {string.Join(", ", violations)}");
        }
    }

    /// <summary>
    /// Module handlers and domain code must inject TimeProvider and call
    /// timeProvider.GetUtcNow().UtcDateTime — never DateTime.UtcNow directly.
    /// DateTime.UtcNow is not mockable, which makes time-sensitive unit tests non-deterministic.
    /// Infrastructure code (Shared/Infrastructure) is excluded — jobs and interceptors
    /// may use DateTime.UtcNow for operational timestamps.
    /// </summary>
    [Fact]
    public void ModuleAndDomainCode_ShouldNotUseDateTimeUtcNow()
    {
        var srcDir = FindSrcDirectory();
        if (srcDir is null)
            return; // Skip in environments where source is not present (e.g. published artifacts)

        var searchRoots = new[]
        {
            Path.Combine(srcDir, "Modules"),
            Path.Combine(srcDir, "Shared", "Domain"),
        };

        var violations = searchRoots
            .Where(Directory.Exists)
            .SelectMany(root => Directory.GetFiles(root, "*.cs", SearchOption.AllDirectories))
            .Where(f => File.ReadAllText(f).Contains("DateTime.UtcNow"))
            .Select(f => Path.GetRelativePath(srcDir, f))
            .ToList();

        violations.Should().BeEmpty(
            because: "module handlers and domain code must inject TimeProvider and call " +
                     "timeProvider.GetUtcNow().UtcDateTime instead of DateTime.UtcNow");
    }

    private static string? FindSrcDirectory()
    {
        var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "ModularMonolith.slnx")))
                return Path.Combine(dir.FullName, "src");
            dir = dir.Parent;
        }
        return null;
    }

    private static bool IsSubclassOfGeneric(Type type, Type genericBase)
    {
        var current = type.BaseType;
        while (current is not null && current != typeof(object))
        {
            if (current.IsGenericType && current.GetGenericTypeDefinition() == genericBase)
                return true;
            current = current.BaseType;
        }

        return false;
    }
}
