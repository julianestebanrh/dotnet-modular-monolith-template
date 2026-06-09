using System.Diagnostics.Metrics;

namespace ModularMonolith.Shared.Infrastructure.Metrics;

public sealed class ModularMonolithMetrics : IDisposable
{
    public const string MeterName = "ModularMonolith";

    private readonly Meter _meter;
    private readonly Counter<long> _usersRegistered;
    private readonly Counter<long> _outboxMessagesProcessed;
    private readonly Counter<long> _outboxMessagesFailed;

    public ModularMonolithMetrics()
    {
        _meter = new Meter(MeterName);
        _usersRegistered = _meter.CreateCounter<long>(
            "modular_monolith.users.registered",
            "users",
            "Total users registered");
        _outboxMessagesProcessed = _meter.CreateCounter<long>(
            "modular_monolith.outbox.processed",
            "messages",
            "Total outbox messages processed successfully");
        _outboxMessagesFailed = _meter.CreateCounter<long>(
            "modular_monolith.outbox.failed",
            "messages",
            "Total outbox messages dead-lettered after max retries");
    }

    public void RecordUserRegistered() => _usersRegistered.Add(1);
    public void RecordOutboxMessageProcessed() => _outboxMessagesProcessed.Add(1);
    public void RecordOutboxMessageFailed() => _outboxMessagesFailed.Add(1);

    public void Dispose() => _meter.Dispose();
}
