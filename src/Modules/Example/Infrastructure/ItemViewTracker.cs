using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModularMonolith.Modules.Example.Application;

namespace ModularMonolith.Modules.Example.Infrastructure;

/// <summary>
/// Fire-and-forget item view tracker.
/// Uses IServiceScopeFactory to create a fresh DI scope per background task so that
/// scoped services (e.g. DbContext) are safe to resolve inside the Task.Run callback.
///
/// Exceptions are swallowed — tracking MUST never crash the caller.
/// This is a demo implementation (logs only, no persistence).
/// </summary>
internal sealed partial class ItemViewTracker(
    IServiceScopeFactory scopeFactory,
    ILogger<ItemViewTracker> logger) : IItemViewTracker
{
    [LoggerMessage(Level = LogLevel.Information, Message = "Item {ItemId} viewed by {UserId}")]
    private static partial void LogItemViewed(ILogger logger, Guid itemId, Guid? userId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to track view for item {ItemId}")]
    private static partial void LogTrackingFailed(ILogger logger, Exception ex, Guid itemId);

    public void Track(Guid itemId, Guid? userId)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                // Demo: log only. Replace with analytics persistence in real implementations.
                LogItemViewed(logger, itemId, userId);
            }
            catch (Exception ex)
            {
                LogTrackingFailed(logger, ex, itemId);
                // swallow — tracking must never crash the caller
            }
        });
    }
}
