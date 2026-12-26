using Fluid;

namespace ModularMonolith.Shared.Infrastructure.Templating;

/// <summary>
/// Template member access that only reaches what was registered, by exact type and exact (case-sensitive) member
/// name. Fluid 3's default strategy falls back to reflection for any object it meets, so a registered model that
/// exposes a nested object would let a template read every public property of that object. This strategy has no
/// fallback: an unregistered type, or an unregistered member, resolves to nothing and, with strict variables on,
/// fails the render.
/// </summary>
internal sealed class AllowListMemberAccessStrategy : MemberAccessStrategy
{
    private readonly Dictionary<Type, Dictionary<string, MemberAccessor>> _accessors = [];

    public override MemberAccessor GetAccessor(Type type, string name, StringComparer stringComparer)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(name);

        return _accessors.TryGetValue(type, out var members) && members.TryGetValue(name, out var accessor)
            ? accessor
            : null!;
    }

    public override void Register(Type type, string name, MemberAccessor accessor)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(accessor);

        if (!_accessors.TryGetValue(type, out var members))
        {
            members = new Dictionary<string, MemberAccessor>(StringComparer.Ordinal);
            _accessors[type] = members;
        }

        members[name] = accessor;
    }
}
