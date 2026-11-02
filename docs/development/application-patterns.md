# Application Patterns

Use these patterns consistently. They protect query efficiency, deterministic tests, response latency, and cache isolation.

## CQRS and mapping

`ICommand<TResult>` and `IQuery<TResult>` return `ErrorOr<TResult>`. Expected outcomes use explicit errors such as `Error.Validation` and `Error.NotFound`; the logging decorator logs errors as warnings and successes as information.

Mapster has two distinct patterns:

```csharp
// IQueryable -> DTO: translates to SQL and selects only required columns.
var items = await dbContext.Items.AsNoTracking()
    .ProjectTo<ItemSummaryDto>(TypeAdapterConfig.GlobalSettings)
    .ToListAsync(ct);

// Materialized entity -> DTO: map in memory.
return entity.Adapt<CreateItemResponse>();
```

Never call `Adapt<T>()` on an unmaterialized `IQueryable`; it defeats query projection. Each module scans its assembly for `IRegister` implementations with `TypeAdapterConfig.GlobalSettings.Scan(AssemblyReference.Assembly)` and registers `services.AddMapster()`.

## HTTP idempotency: opt in at the owner

For a business write that must survive concurrent retries, use **module-owned PostgreSQL idempotency**, not the legacy response cache. The key, business write and Outbox commit together in the owner's DbContext/schema. This protects participating database writes; it does **not** promise exactly-once external effects. Outbox delivery remains at-least-once and consumers remain idempotent.

<!--#if (ExampleModule)-->
### Working reference: CreateItem

`POST /api/v1/items` is authorized before its endpoint reads `Idempotency-Key`. The endpoint carries `OwnerIdempotencyMetadata`, so the legacy middleware never captures or replays this operation.

| Request | Result |
|---|---|
| No header | Existing behavior: every valid request creates a new item and its Outbox events. |
| Valid GUID header | Scope is authenticated caller + stable operation `example.items.create.v1` + canonical key, within the Example owner schema. |
| Same scope and same semantic input | Replay the committed `201`, exact JSON body, `Content-Type` and `Location`; add `Idempotent-Replayed: true`. |
| Same scope and different valid input | `409` with title `The Idempotency-Key was already used with a different request.`; no new item, Outbox event or ledger write. |
| Invalid, repeated or overlong header | `422` with detail `The Idempotency-Key header must be a valid GUID.`; no business write. |
| Invalid command | Existing validation error; no key is consumed. |

Keys accept the existing `Guid.TryParse` formats (`D`, `N`, `B`, `P`, `X`, including surrounding whitespace within the bound), up to **128 characters** before normalization. They are stored as canonical 36-character GUIDs. A header omitted by a client transport is indistinguishable from no header.

The fingerprint hashes the semantic command's `Name`, not raw JSON, so JSON whitespace/property order does not change the request identity. Unused query parameters do not alter this operation. The ledger stores no raw request payload: its response is only the generated item identifier and approved HTTP metadata.

Start with `Features/CreateItem/CreateItemEndpoint.cs`, `CreateItemCommandHandler.cs`, and `Infrastructure/Persistence/Configurations/IdempotencyEntryConfiguration.cs` in the Example module. PostgreSQL integration tests cover concurrent requests, caller/operation isolation, last-write rollback, response-write loss and a lost commit acknowledgment inside the provider execution strategy.

<!--#endif-->
### Adopting another operation

1. Keep authorization and validation in the existing endpoint/decorator pipeline. Add `OwnerIdempotencyMetadata` to bypass legacy replay; the marker alone does not implement idempotency.
2. Map `IdempotencyEntry` with Fluent API in the owner's schema, using composite key `(UserId, Operation, Key)` and an appropriate `UserIsolation` filter. Generate a new owner migration; never reference another module's assembly or centralize the ledger in a shared DbContext.
3. Call `PostgresIdempotency.ExecuteAsync` from the owner handler with its DbContext, authenticated caller, stable versioned operation name, normalized key and a fingerprint of all business-relevant input. There is no new dispatcher or command bus.
4. Create aggregates **inside** the write delegate on every execution attempt. Save the aggregate and owner Outbox there; let ordinary `SaveChangesAsync` set audit timestamps. Return an explicitly approved `IdempotencyResponse`. The helper saves the ledger last and commits the complete transaction.
5. Replay the stored representation instead of reserializing current domain state. Persist only needed status/body/content-type/location, never cookies, authorization headers, credentials, bearer URLs or auth token responses. Security and transport headers are generated per request, not copied from the ledger.

The helper requires a clean, operation-owned unit of work: do not stage unrelated changes first, nest a manual transaction, call another handler, or perform external effects in its delegate. It runs the manual transaction inside the provider execution strategy, clears tracked state on each retry, takes a transaction-scoped advisory lock, then reads the composite ledger key under Read Committed. Waiting requests observe the winner's committed row; a rollback releases the lock and consumes no key. A transient lost commit acknowledgment retries the ledger lookup rather than the committed business write. See [persistence and migrations](persistence-and-migrations.md#owner-idempotency-ledgers).

### Legacy global response replay is weaker

`IdempotencyKeyMiddleware` remains a **best-effort 30-minute cache**, not transactional write protection. Concurrent misses, cache eviction/outages, or a crash between committing a write and caching its response can execute a write again. Replay uses the keyed best-effort cache described below: Redis failure or timeout becomes a miss, and a failed response-cache write does not prevent delivery of the captured response. During an outage requests execute normally but are not replayed. Different payloads do not conflict in this mode; they have different cache entries.

- It applies only to authenticated, non-auth POST/PUT/PATCH requests without owner metadata. Authentication routes and anonymous callers bypass it; auth token responses never enter this cache through those routes.
- Its versioned cache key hashes caller, method, path base/path, raw query, content type, canonical GUID and raw body digest. Old user/path-only cache entries are not reused.
- Only successful responses without `Set-Cookie` or `Cache-Control: no-store` are cached. Replay preserves body bytes, status, content type and location. Other response headers are not durable replay metadata.
- Requests without `Content-Length` (including chunked uploads), or larger than 64 KiB, bypass caching without introducing request buffering. Only a known, bounded body is buffered for its fingerprint and left available to the endpoint; downstream reads of unknown-length bodies cannot trigger disk spooling introduced by this middleware. Missing keys and nonparticipating methods pass through unchanged. Owner-opted transactional operations do not use this legacy body-buffering path.

Do not use either mechanism as an authorization substitute or as permission to persist sensitive responses. Prefer owner opt-in for important business writes, and document the operation's retention and response-safety decisions.

## Fire-and-forget work

Use this only for non-critical effects such as analytics or view tracking. The method returns `void`, has no `Async` suffix, creates an async scope through `IServiceScopeFactory`, logs and swallows every exception, and is never awaited or blocked at the caller.

```csharp
public void Track(ItemId id)
{
    _ = Task.Run(async () =>
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            // Perform non-critical work.
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "View tracking failed for item {Id}", id);
        }
    });
}
```

Use the Outbox for must-deliver effects and Hangfire for scheduled or durable background work; see [Outbox vs Hangfire](../architecture/outbox-vs-hangfire.md).

## TimeProvider

`TimeProvider.System` is registered Singleton. Handlers and services inject it and use `timeProvider.GetUtcNow().UtcDateTime`; Domain methods receive a plain `DateTime utcNow` parameter. Do not call `DateTime.UtcNow` in Modules or Shared.Domain. Infrastructure jobs and DbContexts may use it for operational timestamps.

Use `FakeTimeProvider` from `Microsoft.Extensions.TimeProvider.Testing` in unit tests. `DomainPurityTests.ModuleAndDomainCode_ShouldNotUseDateTimeUtcNow` protects this rule.

## Cursor pagination

All list endpoints return `PagedResult<T>(IReadOnlyList<T> Items, string? NextCursor)`. `CursorHelper` encodes an opaque Base64 `{ticks}:{guid}` value.

1. Decode a supplied cursor and filter items older than its `(CreatedAt, Id)` pair.
2. Order by `CreatedAt DESC`, then `Id DESC`.
3. Take `pageSize + 1`, never a `COUNT(*)`.
4. Return the first `pageSize` items and encode the final item as `NextCursor` only when one extra item exists.

`NextCursor` is `null` on the last page.

## Query caching

Opt in with `ICacheableQuery<TResult>` and `AddCachedQueryHandler`. The pipeline becomes `Cache -> Logging -> Handler`; cache hits skip logging and the handler.

The query pipeline and legacy HTTP replay resolve the **keyed singleton** `ICacheService` using `CacheServiceKeys.BestEffort`. Redis failures and timeouts become cache misses (`GetAsync` returns default, `ExistsAsync` returns false); failed writes and removals are no-ops. Each Redis operation has a private **500 ms deadline**, independently bounded even if the driver ignores cancellation. Genuine caller cancellation still propagates. A failure opens a shared, thread-safe **30-second circuit breaker**: requests during the cool-down skip Redis entirely, then the next operation probes again. Concurrent probes are allowed, each with the same deadline. Only breaker openings emit a warning, with the exception type but no keys, values or exception objects.

Misses run the database/handler normally. The breaker is process-local; a fresh instance or a probe after cool-down can pay the deadline once. Timed-out Redis operations may complete later. Invalidation is also best-effort: an entry written before an outage can survive a failed removal and reappear after recovery until its original TTL expires, bounded by `CacheDuration`. Use this only where that staleness is acceptable. There are currently no application callers of `RemoveAsync`; new invalidation callers must explicitly select the appropriate cache policy.

**Never use Redis or the best-effort cache for a security decision or transactional idempotency/write guarantee.** Redis is cache-only. The JTI denylist uses scoped Identity PostgreSQL persistence, independent of Redis; cache fallback never bypasses bearer-token validation. The unkeyed `ICacheService` singleton remains as the raw adapter used internally by the best-effort wrapper and for adopters who explicitly require propagated cache failures; no application/security consumer uses it directly. Retaining this registration avoids changing the existing wrapper/registration contract, not a second security policy.

```csharp
public sealed record GetProductsQuery(string? Cursor, int PageSize = 20)
    : ICacheableQuery<PagedResult<ProductDto>>
{
    public string CacheKey => $"products:{Cursor ?? "start"}:{PageSize}";
    public TimeSpan CacheDuration => TimeSpan.FromMinutes(5);
}
```

- Prefix keys with module/resource so they are globally unique.
- Never cache user-specific data under a shared key.
- Invalidate affected keys after writes.
- Prefer stable, read-heavy data such as administrative lists.
- `ICacheService` is Singleton; this permits use from background jobs and avoids scoped-service resolution failures. `RegistrationTests.ICacheService_MustBeRegisteredAsSingleton` enforces its lifetime.
