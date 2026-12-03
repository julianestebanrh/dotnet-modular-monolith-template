using ErrorOr;
using Microsoft.Extensions.Logging;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Application.Ports;

namespace ModularMonolith.Shared.Application.Pipeline;

internal sealed partial class CachingQueryHandlerDecorator<TQuery, TResult>(
    IQueryHandler<TQuery, TResult> inner,
    ICacheService cache,
    ILogger<CachingQueryHandlerDecorator<TQuery, TResult>> logger)
    : IQueryHandler<TQuery, TResult>
    where TQuery : ICacheableQuery<TResult>
{
    public async Task<ErrorOr<TResult>> Handle(TQuery query, CancellationToken ct)
    {
        var cached = await cache.GetAsync<TResult>(query.CacheKey, ct);
        if (cached is not null)
        {
            LogCacheHit(logger, query.CacheKey);
            return cached;
        }

        var result = await inner.Handle(query, ct);

        if (!result.IsError)
            await cache.SetAsync(query.CacheKey, result.Value, query.CacheDuration, ct);

        return result;
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Cache hit: {CacheKey}")]
    private static partial void LogCacheHit(ILogger logger, string cacheKey);
}
