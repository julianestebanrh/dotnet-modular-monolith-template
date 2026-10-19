using System.Collections.Concurrent;
using Serilog.Core;
using Serilog.Events;

namespace ModularMonolith.IntegrationTests.Infrastructure;

/// <summary>
/// Test-only ring buffer of the most recent server errors, so an intermittent HTTP 500 in a test
/// reports the exception that caused it instead of only the generic ProblemDetails body. The API host
/// uses Serilog with ReadFrom.Services, so registering this sink in DI is enough to receive events.
/// </summary>
public sealed class CapturedServerErrorsSink : ILogEventSink
{
    private const int Capacity = 25;
    private readonly ConcurrentQueue<string> _entries = new();

    public void Emit(LogEvent logEvent)
    {
        if (logEvent.Level < LogEventLevel.Error) return;
        _entries.Enqueue($"[{logEvent.Level}] {logEvent.RenderMessage(System.Globalization.CultureInfo.InvariantCulture)} {logEvent.Exception}");
        while (_entries.Count > Capacity) _entries.TryDequeue(out _);
    }

    /// <summary>Returns the buffered entries, newest last.</summary>
    public string Describe() => _entries.IsEmpty ? "no server errors captured" : string.Join(Environment.NewLine, _entries);
}
