namespace ModularMonolith.Shared.Application.Abstractions;

/// <summary>
/// Opt-in marker for queries whose results should be cached.
/// Implement this on a query record to activate the CachingQueryHandlerDecorator.
/// Use AddCachedQueryHandler instead of AddQueryHandler to wire the decorator.
/// </summary>
public interface ICacheableQuery<TResult> : IQuery<TResult>
{
    string CacheKey { get; }
    TimeSpan CacheDuration { get; }
}
