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
