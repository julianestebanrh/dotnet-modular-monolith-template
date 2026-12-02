using ModularMonolith.Shared.Domain;

namespace ModularMonolith.Shared.Contracts.Events;

/// <summary>
/// Raised by Files through its Outbox after generation fails; consumed by the owner module
/// to update its business state. Reason is one of FileRecord's public SafeError messages:
/// a stable, non-sensitive failure classification, never exception text or model values.
/// </summary>
[EventTypeName("files.generation-failed")]
public sealed record FileGenerationFailedEvent(
    Guid FileId,
    string OwnerModule,
    string OwnerType,
    string OwnerId,
    string IdempotencyKey,
    string Reason);
