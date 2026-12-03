using System.Buffers.Binary;
using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ErrorOr;
using Microsoft.EntityFrameworkCore;
using ModularMonolith.Shared.Application.Idempotency;

namespace ModularMonolith.Shared.Infrastructure.Idempotency;

/// <summary>
/// A transaction helper, not a dispatcher. The caller supplies its own module context and replay-safe write.
/// Everything in the delegate must be database-local; external effects belong in that owner's Outbox.
/// </summary>
public static class PostgresIdempotency
{
    public static string Fingerprint<T>(T semanticRequest) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(semanticRequest)));

    public static async Task<ErrorOr<IdempotencyResponse>> ExecuteAsync(
        DbContext owner, Guid userId, string operation, string key, string fingerprint,
        Func<CancellationToken, Task<IdempotencyResponse>> write,
        TimeProvider timeProvider, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(write);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentException.ThrowIfNullOrWhiteSpace(operation);
        if (userId == Guid.Empty) return Error.Unauthorized();
        if (operation.Length > 200) throw new ArgumentOutOfRangeException(nameof(operation));
        if (!IdempotencyKey.TryNormalize(key, out var normalizedKey))
            return Error.Validation("Idempotency.InvalidKey", IdempotencyKey.InvalidKeyMessage);
        if (owner.ChangeTracker.HasChanges())
            throw new InvalidOperationException("Start the idempotent operation before staging any writes.");

        // Include the owner schema as well as caller/operation/key. A hash collision only serializes
        // unrelated work; the complete composite primary key below still decides replay identity.
        var scope = JsonSerializer.Serialize(new[] { owner.Model.GetDefaultSchema(), userId.ToString(), operation, normalizedKey });
        var lockId = BinaryPrimitives.ReadInt64BigEndian(SHA256.HashData(Encoding.UTF8.GetBytes(scope)));
        return await owner.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            // A retry after an uncertain commit must read the durable ledger, not tracked stale state.
            // The operation owns this context's unit of work; recreate aggregates inside write on each attempt.
            owner.ChangeTracker.Clear();
            await using var transaction = await owner.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
            await owner.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({lockId})", ct);
            var existing = await owner.Set<IdempotencyEntry>().AsNoTracking().SingleOrDefaultAsync(
                entry => entry.UserId == userId && entry.Operation == operation && entry.Key == normalizedKey, ct);
            if (existing is not null)
            {
                if (!string.Equals(existing.Fingerprint, fingerprint, StringComparison.Ordinal))
                    return Error.Conflict("Idempotency.RequestConflict",
                        "The Idempotency-Key was already used with a different request.").ToErrorOr<IdempotencyResponse>();
                return existing.Replay().ToErrorOr();
            }

            var response = await write(ct);
            if (response.StatusCode is < 200 or > 299)
                throw new InvalidOperationException("Only successful, non-sensitive responses may enter the owner ledger.");
            owner.Set<IdempotencyEntry>().Add(IdempotencyEntry.Create(userId, operation, normalizedKey,
                fingerprint, response, timeProvider.GetUtcNow().UtcDateTime));
            await owner.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return response.ToErrorOr();
        });
    }
}
