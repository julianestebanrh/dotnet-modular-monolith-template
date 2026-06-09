namespace ModularMonolith.Modules.Identity.Domain.ValueObjects;

public sealed record RefreshTokenId(Guid Value)
{
    public static RefreshTokenId New() => new(Guid.NewGuid());
    public static RefreshTokenId From(Guid value) => new(value);
}
