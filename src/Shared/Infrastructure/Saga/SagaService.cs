using Microsoft.EntityFrameworkCore;

namespace ModularMonolith.Shared.Infrastructure.Saga;

/// <summary>
/// Scoped implementation of ISagaService.
/// Both SaveAsync variants issue a SINGLE db.SaveChangesAsync — atomicity is guaranteed because
/// SagaInstance and SagaOutboxMessage both live in SagaModuleDbContext (same DB transaction).
/// </summary>
internal sealed class SagaService(SagaModuleDbContext db, TimeProvider timeProvider) : ISagaService
{
    public Task<SagaInstance?> FindAsync(string sagaType, Guid correlationId, CancellationToken ct = default)
        => db.SagaInstances
            .FirstOrDefaultAsync(s => s.SagaType == sagaType && s.CorrelationId == correlationId, ct);

    public async Task<SagaInstance> GetOrCreateAsync(
        string sagaType,
        Guid correlationId,
        string firstStep,
        string data,
        DateTime deadlineUtc,
        DateTime utcNow,
        CancellationToken ct = default)
    {
        var existing = await FindAsync(sagaType, correlationId, ct);
        if (existing is not null)
            return existing;

        var saga = SagaInstance.Create(sagaType, correlationId, firstStep, data, deadlineUtc, utcNow);
        db.SagaInstances.Add(saga);
        return saga;
    }

    public async Task SaveAsync<TEvent>(SagaInstance saga, TEvent nextEvent, CancellationToken ct = default)
        where TEvent : notnull
    {
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        var msg = SagaOutboxMessage.Create(saga.Id, nextEvent, utcNow);
        db.SagaOutboxMessages.Add(msg);
        // Both the SagaInstance UPDATE and the SagaOutboxMessage INSERT commit in one transaction (SC-06)
        await db.SaveChangesAsync(ct);
    }

    public Task SaveAsync(SagaInstance saga, CancellationToken ct = default)
        => db.SaveChangesAsync(ct);
}
