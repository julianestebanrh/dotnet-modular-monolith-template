namespace ModularMonolith.Shared.Application.Idempotency;

/// <summary>Marks an endpoint whose owner, not the legacy response cache, handles idempotency.</summary>
public sealed record OwnerIdempotencyMetadata(string Operation);
