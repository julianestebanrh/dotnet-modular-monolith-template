using ModularMonolith.Shared.Domain;

namespace ModularMonolith.Shared.Contracts.Events;

/// <summary>
/// Raised by the owner module through its own transactional Outbox; consumed only by Files
/// to request PDF generation. Carries references only, never model data or PII beyond the
/// opaque owner identifier. The owner supplies and authorizes the model through its provider.
/// </summary>
[EventTypeName("files.generation-requested")]
public sealed record FileGenerationRequestedEvent(
    string OwnerModule,
    string OwnerType,
    string OwnerId,
    string TemplateKey,
    string IdempotencyKey);
