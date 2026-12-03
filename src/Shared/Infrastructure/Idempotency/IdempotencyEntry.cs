using ModularMonolith.Shared.Application.Idempotency;
using ModularMonolith.Shared.Domain;

namespace ModularMonolith.Shared.Infrastructure.Idempotency;

/// <summary>Mapped by each opting-in module into its own schema; never a central shared ledger.</summary>
public sealed class IdempotencyEntry : IUserOwned
{
    public Guid UserId { get; private set; }
    public string Operation { get; private set; } = string.Empty;
    public string Key { get; private set; } = string.Empty;
    public string Fingerprint { get; private set; } = string.Empty;
    public int StatusCode { get; private set; }
    public string Body { get; private set; } = string.Empty;
    public string ContentType { get; private set; } = string.Empty;
    public string? Location { get; private set; }
    public DateTime CreatedAt { get; private set; }

    private IdempotencyEntry() { }

    public static IdempotencyEntry Create(Guid userId, string operation, string key, string fingerprint,
        IdempotencyResponse response, DateTime utcNow) => new()
    {
        UserId = userId,
        Operation = operation,
        Key = key,
        Fingerprint = fingerprint,
        StatusCode = response.StatusCode,
        Body = response.Body,
        ContentType = response.ContentType,
        Location = response.Location,
        CreatedAt = utcNow
    };

    public IdempotencyResponse Replay() => new(StatusCode, Body, ContentType, Location, Replayed: true);
}
