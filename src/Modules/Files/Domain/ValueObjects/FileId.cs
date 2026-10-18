using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace ModularMonolith.Modules.Files.Domain.ValueObjects;

public sealed record FileId(Guid Value) : IComparable<FileId>
{
    public static FileId New() => new(Guid.NewGuid());
    public static FileId From(Guid value) => new(value);

    public int CompareTo(FileId? other) => Value.CompareTo(other?.Value ?? Guid.Empty);

    public static bool operator <(FileId left, FileId right) => left.CompareTo(right) < 0;
    public static bool operator >(FileId left, FileId right) => left.CompareTo(right) > 0;
    public static bool operator <=(FileId left, FileId right) => left.CompareTo(right) <= 0;
    public static bool operator >=(FileId left, FileId right) => left.CompareTo(right) >= 0;

    public static readonly ValueConverter<FileId, Guid> Converter =
        new(id => id.Value, value => FileId.From(value));
}
