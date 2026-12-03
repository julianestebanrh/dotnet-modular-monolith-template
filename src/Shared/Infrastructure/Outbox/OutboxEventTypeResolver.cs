using System.Collections.Concurrent;
using System.Reflection;
using ModularMonolith.Shared.Domain;

namespace ModularMonolith.Shared.Infrastructure.Outbox;

internal static class OutboxEventTypeResolver
{
    private static readonly ConcurrentDictionary<string, Type> ResolvedTypes = new(StringComparer.Ordinal);

    /// <summary>Resolves stable aliases first, then legacy assembly-qualified CLR names.</summary>
    public static Type? Resolve(string typeName)
    {
        if (ResolvedTypes.TryGetValue(typeName, out var cached))
            return cached;

        var byAlias = AppDomain.CurrentDomain.GetAssemblies()
            .SelectMany(assembly =>
            {
                try { return assembly.GetTypes(); }
                catch (ReflectionTypeLoadException ex) { return ex.Types.OfType<Type>(); }
            })
            .FirstOrDefault(type => type.GetCustomAttribute<EventTypeNameAttribute>()?.Name == typeName);
        var resolved = byAlias ?? Type.GetType(typeName);
        // Do not cache misses: an event assembly may be loaded later in the process lifetime.
        return resolved is null ? null : ResolvedTypes.GetOrAdd(typeName, resolved);
    }
}
