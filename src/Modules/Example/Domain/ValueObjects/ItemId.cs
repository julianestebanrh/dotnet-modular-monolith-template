using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace ModularMonolith.Modules.Example.Domain.ValueObjects;

public sealed record ItemId(Guid Value)
{
    public static ItemId New() => new(Guid.NewGuid());
    public static ItemId From(Guid value) => new(value);

    public static readonly ValueConverter<ItemId, Guid> Converter =
        new(id => id.Value, value => ItemId.From(value));
}
