namespace ModularMonolith.Shared.Application.Ports;

/// <summary>Named cache policies. The unkeyed ICacheService remains strict.</summary>
public static class CacheServiceKeys
{
    /// <summary>
    /// Loss-tolerant caching only. NEVER use for authorization, token revocation,
    /// or transactional idempotency/write guarantees: failures become misses/no-ops.
    /// </summary>
    public const string BestEffort = "best-effort";
}
