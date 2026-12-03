using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace ModularMonolith.Modules.Example.Domain.ValueObjects;

public sealed record ItemId(Guid Value) : IComparable<ItemId>
{
    public static ItemId New() => new(Guid.NewGuid());
    public static ItemId From(Guid value) => new(value);

    public int CompareTo(ItemId? other) => Value.CompareTo(other?.Value ?? Guid.Empty);

    public static bool operator <(ItemId left, ItemId right) => left.CompareTo(right) < 0;
    public static bool operator >(ItemId left, ItemId right) => left.CompareTo(right) > 0;
    public static bool operator <=(ItemId left, ItemId right) => left.CompareTo(right) <= 0;
    public static bool operator >=(ItemId left, ItemId right) => left.CompareTo(right) >= 0;

    public static readonly ValueConverter<ItemId, Guid> Converter =
        new(id => id.Value, value => ItemId.From(value));
}
