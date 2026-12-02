using System.Diagnostics;

namespace ModularMonolith.Shared.Infrastructure.Outbox;

/// <summary>
/// Spans for asynchronous Outbox delivery. A message span continues the trace stored in
/// <see cref="OutboxMessage.TraceParent"/>, and each handler runs in a child span, so the work a request triggers
/// appears in the same trace as the request. ServiceDefaults subscribes to every <c>ModularMonolith.*</c> source.
/// Tags carry identifiers and outcomes only, never payload data.
/// </summary>
public static class OutboxTelemetry
{
    public const string ActivitySourceName = "ModularMonolith.Outbox";

    internal static readonly ActivitySource Source = new(ActivitySourceName);

    internal static Activity? StartProcess(OutboxMessage message, string contextName)
    {
        // An unparsable or absent traceparent starts a new root trace rather than failing delivery.
        ActivityContext.TryParse(message.TraceParent, traceState: null, isRemote: true, out var parent);

        var activity = Source.StartActivity($"outbox process {message.Type}", ActivityKind.Consumer, parent);
        activity?.SetTag("messaging.system", "outbox");
        activity?.SetTag("messaging.operation.type", "process");
        activity?.SetTag("messaging.destination.name", contextName);
        activity?.SetTag("messaging.message.id", message.Id.ToString());
        activity?.SetTag("outbox.event_type", message.Type);
        activity?.SetTag("outbox.attempt", message.RetryCount + 1);
        return activity;
    }

    internal static Activity? StartHandler(string handlerKey)
    {
        var activity = Source.StartActivity($"outbox handle {handlerKey}", ActivityKind.Internal);
        activity?.SetTag("outbox.handler", handlerKey);
        return activity;
    }

    internal static void Complete(Activity? activity, OutboxMessage message)
    {
        if (activity is null) return;

        var outcome = message.DeadLetteredOnUtc is not null ? "dead_lettered"
            : message.ProcessedOnUtc is not null ? "processed"
            : "retry_scheduled";
        activity.SetTag("outbox.outcome", outcome);
        activity.SetStatus(outcome == "processed" ? ActivityStatusCode.Ok : ActivityStatusCode.Error, outcome == "processed" ? null : outcome);
    }
}
