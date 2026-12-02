using ModularMonolith.Shared.Domain;

namespace ModularMonolith.Shared.Contracts.Events;

/// <summary>
/// Raised by Files through its Outbox after a file is stored and ready.
/// Consumed by the owner module to update its business state; access authorization remains
/// the owner's responsibility. No storage keys or temporary bearer URLs are included.
/// </summary>
[EventTypeName("files.file-ready")]
public sealed record FileReadyEvent(
    Guid FileId,
    string OwnerModule,
    string OwnerType,
    string OwnerId,
    string IdempotencyKey,
    string ContentType,
    long Size);
