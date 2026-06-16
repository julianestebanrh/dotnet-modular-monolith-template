using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ModularMonolith.Shared.Infrastructure.Saga;

/// <summary>
/// Hangfire recurring job that scans for Running sagas past their deadline and triggers compensation.
/// Cron: every 60 seconds (conservative — deadlines are minutes-scale).
/// Uses FOR UPDATE SKIP LOCKED for multi-instance safety.
/// For each timed-out saga: transitions Running → Compensating and queues the compensation event
/// atomically via ISagaService.SaveAsync (SC-13).
/// Healthy sagas (deadline in future) are never touched (SC-14).
/// </summary>
public sealed partial class SagaTimeoutJob(
    IServiceScopeFactory scopeFactory,
    TimeProvider timeProvider,
    ILogger<SagaTimeoutJob> logger)
{
    private const int BatchSize = 20;

    // Pre-built SQL: BatchSize must be a literal in LIMIT (cannot be a parameter)
    private static readonly string FetchExpiredSql =
        "SELECT * FROM saga.saga_instances " +
        "WHERE status = 'Running' AND deadline_utc < {0} " +
        "ORDER BY deadline_utc " +
        $"LIMIT {BatchSize} " +
        "FOR UPDATE SKIP LOCKED";

    public async Task Execute()
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SagaModuleDbContext>();
        var sagaService = scope.ServiceProvider.GetRequiredService<ISagaService>();
        var definitions = scope.ServiceProvider.GetServices<ISagaDefinition>().ToList();

        var utcNow = timeProvider.GetUtcNow().UtcDateTime;

        var expiredSagas = await FetchExpiredAsync(db, utcNow);

        foreach (var saga in expiredSagas)
        {
            var definition = definitions.FirstOrDefault(d =>
                string.Equals(d.SagaType, saga.SagaType, StringComparison.Ordinal));

            if (definition is null)
            {
                LogMissingDefinition(logger, saga.SagaType, saga.Id);
                continue;
            }

            try
            {
                saga.StartCompensation("Deadline exceeded", utcNow);
                var compensationEvent = definition.BuildCompensationEvent(saga);
                await sagaService.SaveAsync(saga, compensationEvent, CancellationToken.None);

                LogTimeout(logger, saga.SagaType, saga.Id, saga.CorrelationId);
            }
            catch (Exception ex)
            {
                LogTimeoutError(logger, ex, saga.SagaType, saga.Id);
            }
        }
    }

    private static Task<List<SagaInstance>> FetchExpiredAsync(SagaModuleDbContext db, DateTime utcNow)
    {
        // FromSqlRaw: FetchExpiredSql is a static readonly field (not user input).
        // utcNow is passed as a positional {0} parameter — safe from SQL injection.
#pragma warning disable EF1002 // static readonly field + positional parameter, not user input
        return db.SagaInstances
            .FromSqlRaw(FetchExpiredSql, utcNow)
            .ToListAsync();
#pragma warning restore EF1002
    }

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "SagaTimeoutJob: no ISagaDefinition registered for saga_type '{SagaType}' (saga_id={SagaId}). Skipping.")]
    private static partial void LogMissingDefinition(ILogger logger, string sagaType, Guid sagaId);

    [LoggerMessage(Level = LogLevel.Information,
        Message = "SagaTimeoutJob: saga '{SagaType}' (id={SagaId}, correlationId={CorrelationId}) timed out — compensation queued.")]
    private static partial void LogTimeout(ILogger logger, string sagaType, Guid sagaId, Guid correlationId);

    [LoggerMessage(Level = LogLevel.Error,
        Message = "SagaTimeoutJob: error processing timed-out saga '{SagaType}' (id={SagaId}).")]
    private static partial void LogTimeoutError(ILogger logger, Exception ex, string sagaType, Guid sagaId);
}
