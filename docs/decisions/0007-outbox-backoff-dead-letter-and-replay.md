# Retry Outbox messages with exponential backoff, dead-letter explicitly and replay only by an operator

**Status:** Accepted

## Context

The Outbox processor retried a failing message on every 10-second pass, three times, and then marked it processed with an error. A dependency outage of a few minutes (SMTP, object storage) therefore exhausted every pending message almost at once, and a message that was given up on was indistinguishable from a delivered one apart from its `Error` text. There was no supported way to inspect or retry it.

Constraints: delivery stays at-least-once and handlers stay idempotent; credentials in dead-lettered rows are redacted (see ADR 0002), so some messages cannot be replayed; the processor runs on several instances and must not add coordination beyond the existing lease.

Alternatives considered:

- **Fixed-interval retries with a higher cap.** Simple, but it hammers a recovering dependency and still gives up on a message after a short outage.
- **Retry forever.** Nothing is lost, but a poison message (unknown type, undeserializable payload) is retried indefinitely and hides in the backlog.
- **Automatic replay of dead letters.** It would mask the cause and could loop. Whoever owns the failing dependency should decide.
- **A separate dead-letter table.** It adds a copy step that can itself fail; a nullable column and a partial index on the same row are enough.

## Decision

- A failed message is retried with exponential backoff. The delay is written to the existing `locked_until_utc` column, so the claim query that already skips locked rows also skips a message that is waiting to retry. Defaults: 10 attempts (`Outbox:MaxRetries`), first delay 10 s (`RetryBaseDelaySeconds`), doubling up to 15 minutes (`RetryMaxDelaySeconds`), with ±20 % jitter so instances do not retry in step.
- A message that exhausts its attempts, has an unknown event type or cannot be deserialized is **dead-lettered**: `dead_lettered_on_utc` is set in addition to `processed_on_utc`, so the processor never claims it again, and the failure counter is incremented. A partial index on `dead_lettered_on_utc` keeps listing cheap.
- Dead letters are inspected and replayed only through `IOutboxDeadLetterService`, exposed by the Administration module as `GET admin/outbox/dead-letters` and `POST admin/outbox/dead-letters/{messageId}/replay`. Both require the `outbox:manage` permission, which is granted to the built-in `Admin` role. The list never returns payloads.
- Replay clears the dead-letter markers and the retry count and keeps the previous error in `Error`. It is refused when the message is not dead-lettered, when its event type is unknown to the running version, or when the event carries `[OutboxEncrypted]` fields: those were redacted when the message was dead-lettered, so the user repeats the original request instead (resend confirmation, forgot password).
- `CleanupOutboxMessagesJob` deletes dead letters after `Outbox:DeadLetterRetentionDays` (30), longer than the seven days kept for delivered rows.

## Consequences

- A short dependency outage no longer drops messages: roughly 50 minutes of retries elapse before a message is given up on.
- A failing message takes longer to reach the dead-letter state, so backlog and oldest-pending-age alerts fire before the failure counter does. Alert on both.
- A dead letter needs a human. Nothing replays automatically, and a credential-bearing message cannot be replayed at all.
- Every module context gets the same additive migration (`AddOutboxDeadLetter`: a nullable column and a partial index); no existing row is rewritten, and rows given up on by the old logic are not turned into dead letters retroactively.
- Replay re-runs only handlers that are absent from the Inbox, so idempotent handlers stay safe, but a handler without an Inbox marker will run again.
- Adopters who want different timing change `Outbox` options; there is no per-event-type policy.

## Evidence

- `OutboxOptions`, `ProcessOutboxMessagesJob`, `OutboxDeadLetterService`, `CleanupOutboxMessagesJob`, `GetDeadLettersEndpoint`, `ReplayDeadLetterEndpoint`
- `OutboxDeadLetterTests`, `OutboxOptionsTests`, `OutboxHardeningTests`, `OutboxMultiConsumerTests`, `OutboxShutdownTests`
- [Outbox observability](../operations/outbox-observability.md), [runbooks](../operations/runbooks.md), [persistence and migrations](../development/persistence-and-migrations.md), [ADR 0002](0002-outbox-credential-field-encryption.md)
