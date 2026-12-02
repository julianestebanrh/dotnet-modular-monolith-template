using Microsoft.Extensions.Logging;
using ModularMonolith.Shared.Application.Ports;

namespace ModularMonolith.Shared.Infrastructure.Caching;

/// <summary>
/// Loss-tolerant cache with a 500 ms operation deadline and a shared 30-second circuit breaker.
/// Failures become misses/no-ops. NEVER use this service (especially ExistsAsync) for a
/// security decision, authorization, token revocation, or transactional write guarantees.
/// Caller cancellation still propagates. Timed-out operations may complete later;
/// missed invalidations can leave stale data until its original TTL expires.
/// </summary>
internal sealed class BestEffortCacheService(
    ICacheService inner,
    TimeProvider timeProvider,
    ILogger<BestEffortCacheService> logger) : ICacheService
{
    private static readonly TimeSpan OperationTimeout = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan Cooldown = TimeSpan.FromSeconds(30);
    private static readonly Action<ILogger, string, Exception?> LogOpen = LoggerMessage.Define<string>(
        LogLevel.Warning, new EventId(1, "BestEffortCacheUnavailable"),
        "Best-effort cache unavailable; bypassing for 30 seconds. Exception type: {ExceptionType}");
    private OpenCircuit? _circuit;

    public Task<T?> GetAsync<T>(string key, CancellationToken ct = default) =>
        ExecuteAsync(token => inner.GetAsync<T>(key, token), default(T), ct);

    public Task<bool> ExistsAsync(string key, CancellationToken ct = default) =>
        ExecuteAsync(token => inner.ExistsAsync(key, token), false, ct);

    public Task SetAsync<T>(string key, T value, TimeSpan? expiry = null, CancellationToken ct = default) =>
        ExecuteAsync(async token => { await inner.SetAsync(key, value, expiry, token); return true; }, false, ct);

    public Task RemoveAsync(string key, CancellationToken ct = default) =>
        ExecuteAsync(async token => { await inner.RemoveAsync(key, token); return true; }, false, ct);

    private async Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> operation, T fallback, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var observed = Volatile.Read(ref _circuit);
        if (observed is not null && timeProvider.GetElapsedTime(observed.OpenedAt) < Cooldown)
            return fallback;

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(OperationTimeout);
        try
        {
            var pending = operation(deadline.Token);
            // Observe late faults without logging their potentially sensitive exception objects.
            _ = pending.ContinueWith(static failed => { _ = failed.Exception; }, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            // Redis may ignore the token after queuing; bound the caller independently.
            return await pending.WaitAsync(OperationTimeout, ct);
        }
        catch (Exception) when (ct.IsCancellationRequested)
        {
            ct.ThrowIfCancellationRequested();
            throw;
        }
        catch (Exception ex)
        {
            // Only the winning failed probe opens/logs. A concurrent success must not close
            // a circuit another call just opened. Expiry naturally permits the next probe.
            var opened = new OpenCircuit(timeProvider.GetTimestamp());
            if (ReferenceEquals(Interlocked.CompareExchange(ref _circuit, opened, observed), observed))
                LogOpen(logger, ex.GetType().Name, null);
            return fallback;
        }
    }

    private sealed record OpenCircuit(long OpenedAt);
}
