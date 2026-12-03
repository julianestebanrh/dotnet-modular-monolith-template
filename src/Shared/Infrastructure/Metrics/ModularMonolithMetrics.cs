using System.Collections.Concurrent;
using System.Diagnostics.Metrics;

namespace ModularMonolith.Shared.Infrastructure.Metrics;

/// <summary>
/// Application meter. Outbox instruments carry a <c>context</c> tag naming the owning module schema.
/// The backlog gauges report the snapshot taken by the last processor pass, so a stopped processor is visible
/// as a growing <c>oldest_pending_age</c> and a stale <c>last_pass_timestamp</c> instead of silence.
/// </summary>
public sealed class ModularMonolithMetrics : IDisposable
{
    public const string MeterName = "ModularMonolith";

    private const string ContextTag = "context";

    private readonly Meter _meter;
    private readonly TimeProvider _timeProvider;
    private readonly Counter<long> _usersRegistered;
    private readonly Counter<long> _outboxMessagesProcessed;
    private readonly Counter<long> _outboxMessagesRetried;
    private readonly Counter<long> _outboxMessagesFailed;
    private readonly Histogram<double> _outboxPassDuration;
    private readonly ConcurrentDictionary<string, OutboxSnapshot> _outboxSnapshots = new(StringComparer.Ordinal);

    public ModularMonolithMetrics(IMeterFactory meterFactory, TimeProvider timeProvider)
    {
        _timeProvider = timeProvider;
        _meter = meterFactory.Create(MeterName);
        _usersRegistered = _meter.CreateCounter<long>(
            "modular_monolith.users.registered",
            "users",
            "Total users registered");
        _outboxMessagesProcessed = _meter.CreateCounter<long>(
            "modular_monolith.outbox.processed",
            "messages",
            "Total outbox messages processed successfully");
        _outboxMessagesRetried = _meter.CreateCounter<long>(
            "modular_monolith.outbox.retried",
            "messages",
            "Total failed outbox delivery attempts that will be retried");
        _outboxMessagesFailed = _meter.CreateCounter<long>(
            "modular_monolith.outbox.failed",
            "messages",
            "Total outbox messages dead-lettered after max retries");
        _outboxPassDuration = _meter.CreateHistogram<double>(
            "modular_monolith.outbox.pass.duration",
            "s",
            "Duration of one outbox processor pass over one module context");

        _meter.CreateObservableGauge(
            "modular_monolith.outbox.pending",
            () => Observe(snapshot => snapshot.Pending),
            "messages",
            "Unprocessed outbox messages left after the last processor pass");
        _meter.CreateObservableGauge(
            "modular_monolith.outbox.oldest_pending_age",
            () => Observe(snapshot => OldestPendingAgeSeconds(snapshot)),
            "s",
            "Age of the oldest unprocessed outbox message; 0 when the backlog is empty");
        _meter.CreateObservableGauge(
            "modular_monolith.outbox.last_pass_timestamp",
            () => Observe(snapshot => snapshot.PassAtUnixSeconds),
            "s",
            "Unix time of the last completed outbox processor pass");
    }

    public void RecordUserRegistered() => _usersRegistered.Add(1);

    public void RecordOutboxMessageProcessed(string context) =>
        _outboxMessagesProcessed.Add(1, new KeyValuePair<string, object?>(ContextTag, context));

    public void RecordOutboxMessageRetried(string context) =>
        _outboxMessagesRetried.Add(1, new KeyValuePair<string, object?>(ContextTag, context));

    public void RecordOutboxMessageFailed(string context) =>
        _outboxMessagesFailed.Add(1, new KeyValuePair<string, object?>(ContextTag, context));

    public void RecordOutboxPass(string context, TimeSpan duration, long pending, DateTime? oldestPendingUtc)
    {
        _outboxPassDuration.Record(duration.TotalSeconds, new KeyValuePair<string, object?>(ContextTag, context));
        var now = _timeProvider.GetUtcNow();
        _outboxSnapshots[context] = new OutboxSnapshot(
            pending,
            oldestPendingUtc is null ? null : new DateTimeOffset(DateTime.SpecifyKind(oldestPendingUtc.Value, DateTimeKind.Utc)),
            now.ToUnixTimeSeconds());
    }

    public void Dispose() => _meter.Dispose();

    private double OldestPendingAgeSeconds(OutboxSnapshot snapshot) =>
        snapshot.OldestPending is null
            ? 0
            : Math.Max(0, (_timeProvider.GetUtcNow() - snapshot.OldestPending.Value).TotalSeconds);

    private IEnumerable<Measurement<double>> Observe(Func<OutboxSnapshot, double> value) =>
        _outboxSnapshots.Select(entry => new Measurement<double>(
            value(entry.Value),
            new KeyValuePair<string, object?>(ContextTag, entry.Key)));

    private sealed record OutboxSnapshot(long Pending, DateTimeOffset? OldestPending, long PassAtUnixSeconds);
}
