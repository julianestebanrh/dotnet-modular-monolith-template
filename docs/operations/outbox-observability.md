# Outbox observability

The Outbox processor publishes metrics through the `ModularMonolith` meter, already exported by `ServiceDefaults` (OTLP when `OTEL_EXPORTER_OTLP_ENDPOINT` is set). Every Outbox instrument carries a `context` tag with the owning module schema (`identity`, `example`, ...), so a stuck module is visible on its own.

## Signals

| Instrument | Type | Meaning |
|---|---|---|
| `modular_monolith.users.registered` | counter | Successful registrations, counted once after the registration transaction commits (not an Outbox signal; no `context` tag). |
| `modular_monolith.outbox.processed` | counter | Messages whose handlers all succeeded. |
| `modular_monolith.outbox.retried` | counter | Failed delivery attempts that will be retried. |
| `modular_monolith.outbox.failed` | counter | Messages dead-lettered (retries exhausted, unknown type, or undeserializable). Needs human remediation. |
| `modular_monolith.outbox.pending` | gauge | Unprocessed messages left after the last pass. |
| `modular_monolith.outbox.oldest_pending_age` | gauge (s) | Age of the oldest unprocessed message; `0` when the backlog is empty. It keeps growing if the processor stops. |
| `modular_monolith.outbox.last_pass_timestamp` | gauge (Unix s) | When the last pass over the context completed. |
| `modular_monolith.outbox.pass.duration` | histogram (s) | Duration of one pass over one context. |

Counters are recorded only after the pass outcomes are saved, so a failed save that redelivers the batch is not counted twice. Counters are per process and reset on restart; use `increase()`/`rate()` style queries, never absolute values. The backlog gauges come from one aggregate query per context per pass (it uses the partial index `ix_outbox_unprocessed`); if that query fails, the pass still succeeds, a warning is logged and the gauges go stale, which `last_pass_timestamp` exposes.

Exporters rename instruments (for example Prometheus replaces dots and appends unit suffixes); check the exact names in your backend.

## Traces

Every Outbox row stores the W3C `traceparent` of the activity that saved it (`outbox_messages.trace_parent`: the HTTP request, or the handler that raised a follow-up event). When the processor delivers the message it opens an `outbox process <type>` span (kind Consumer, source `ModularMonolith.Outbox`) whose parent is that stored context, plus one `outbox handle <inbox key>` child span per handler. Work done inside a handler (SQL, HTTP, SMTP) nests below it, so one trace in the Aspire dashboard or your OTLP backend covers the request and all its asynchronous consequences, even across retries and replays.

- Message span tags: `messaging.system=outbox`, `messaging.destination.name` (module schema), `messaging.message.id`, `outbox.event_type`, `outbox.attempt` and `outbox.outcome` (`processed`, `retry_scheduled` or `dead_lettered`). Any outcome other than `processed` sets the span status to Error.
- A failing handler span has status Error with only the exception type as description; payloads and exception messages are never recorded.
- A row without a `traceparent` (saved outside a trace, or before this column existed) starts a new trace instead of failing.
- `ServiceDefaults` subscribes to every `ModularMonolith.*` activity source; a new application source with that prefix is exported without further wiring.

## During shutdown

A cooperative early stop still saves the current message, releases the unstarted batch leases, and publishes counters/duration/backlog for that partial pass. Cancellation itself does not increment `retried` or `failed`. `pending` still includes the released messages, ready for another instance. The stopping process's `last_pass_timestamp` then stops advancing normally; contexts skipped due to shutdown retain their previous snapshot. `oldest_pending_age` continues to grow for a non-empty last snapshot until the meter/process exits. Gauges are not reset to zero to pretend work disappeared.

Correlate staleness with deployment/termination events and successor instances before alerting; do not globally silence backlog or dead-letter alerts for a rollout. An Information log `Outbox pass stopped for shutdown with N messages left; leases released` confirms an early-stopped batch was saved. Abrupt kills may emit no final snapshot or log, and five-minute leases then expire naturally. See the [shutdown runbook](runbooks.md#normal-shutdown-and-abrupt-termination) and [termination budget](../api-and-platform-operations.md#termination-budget-finish-one-outbox-message-not-the-batch).

## Alert candidates

Thresholds depend on your traffic, handler latency and on-call policy, so the template does not ship values. Choose and record them in your deployment.

| Condition | Why it matters |
|---|---|
| `now - last_pass_timestamp` above a multiple of the 10-second schedule | The processor is not running or cannot finish a pass (Hangfire down, database unavailable, handler hanging past the five-minute lease). |
| `oldest_pending_age` above your delivery objective | Work is arriving faster than it drains, or a message keeps failing. |
| `pending` rising across several passes | Sustained backlog. |
| Any `failed` increase | A message was dead-lettered; the owning team must decide remediation (see the runbook). |
| High `retried` rate | A downstream dependency (SMTP, storage) is degraded even though nothing is lost yet. |

With several app instances, aggregate the gauges with `max` per `context` (the processors share one table, so each reports the same backlog) and the counters with `sum`.

## Logs

The processor logs one entry per event, never message content: `Outbox message {Id} failed (attempt n/N); next attempt in {DelaySeconds} s` (warning), `... dead-lettered after N retries` (error), `Dead-lettered outbox message {Id} ... queued for replay` (warning), `Could not resolve type` and `Could not deserialize` (error), and `Outbox message {Id} failed for handler {HandlerKey}` (error, with the exception type). Collect at least `Error` level for `ModularMonolith.Shared.Infrastructure.Outbox` and correlate by message id with `outbox_messages.error`.

Follow the [runbook](runbooks.md#stuck-or-failed-hangfire-or-outbox-processing) when an alert fires.
