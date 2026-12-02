namespace ModularMonolith.Shared.Application.Ports;

/// <summary>
/// Opaque references for an owner-scoped model lookup, never model data. The owner decides
/// snapshot versus live data and MUST authorize/scope the lookup inside its idempotent provider.
/// Model types must be registered with AddTemplateModel&lt;T&gt;(); never log model values.
/// </summary>
public sealed record PdfModelRequest(string OwnerType, string OwnerId, string IdempotencyKey);
