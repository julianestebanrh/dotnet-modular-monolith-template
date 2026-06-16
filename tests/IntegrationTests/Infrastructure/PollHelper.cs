#if (Saga)
using Microsoft.EntityFrameworkCore;
using ModularMonolith.Shared.Infrastructure.Saga;
#endif

namespace ModularMonolith.IntegrationTests.Infrastructure;

internal static class PollHelper
{
    /// <summary>
    /// Polls a condition until it returns true or the deadline is reached.
    /// Throws TimeoutException if the condition is not met within the timeout.
    /// </summary>
    public static async Task WaitUntilAsync(
        Func<Task<bool>> condition,
        TimeSpan? timeout = null,
        TimeSpan? interval = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(5));
        var delay = interval ?? TimeSpan.FromMilliseconds(100);

        while (DateTime.UtcNow < deadline)
        {
            if (await condition()) return;
            await Task.Delay(delay);
        }

        throw new TimeoutException(
            $"Condition not met within {(timeout ?? TimeSpan.FromSeconds(5)).TotalSeconds}s");
    }

#if (Saga)
    /// <summary>
    /// Polls the SagaModuleDbContext until the saga with the given correlation ID reaches
    /// the expected status, or throws TimeoutException if the deadline is exceeded.
    /// </summary>
    public static async Task WaitUntilSagaStatusAsync(
        SagaModuleDbContext db,
        Guid correlationId,
        string sagaType,
        SagaStatus expectedStatus,
        TimeSpan? timeout = null,
        TimeSpan? interval = null)
    {
        await WaitUntilAsync(
            async () =>
            {
                var saga = await db.SagaInstances
                    .AsNoTracking()
                    .FirstOrDefaultAsync(s =>
                        s.CorrelationId == correlationId &&
                        s.SagaType == sagaType);
                return saga?.Status == expectedStatus;
            },
            timeout,
            interval);
    }
#endif
}
