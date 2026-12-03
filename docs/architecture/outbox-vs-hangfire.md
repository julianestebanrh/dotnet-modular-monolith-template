# Outbox vs Hangfire — Decision Guide

Use this guide before selecting deferred work for a state change.

Both Outbox and Hangfire handle deferred or async work, but they solve different problems.
Using the wrong one leads to subtle bugs, lost messages, or over-engineered solutions.

---

## Mental Model

| | Outbox | Hangfire |
|---|--------|---------|
| **What it is** | Transactional guarantee for domain events | General-purpose job scheduler |
| **Written in** | Same DB transaction as the business entity | Separate transaction (after the main write) |
| **Triggered by** | Domain events raised inside aggregates | Explicit `.Enqueue()` / `.Schedule()` call |
| **Failure handling** | Exponential backoff (10 attempts, ~50 min), then dead-letter with admin replay | Configurable retries, dashboard visibility |
| **Observability** | `outbox_messages` table | Hangfire dashboard at `/hangfire` |
| **Ordering** | FIFO per context | Not guaranteed |
| **Typical latency** | ~10 seconds (cron interval) | Near-immediate (background thread) |
| **Use for** | Module-to-module communication, email events | Anything that needs scheduling, long jobs, fire-and-forget |

---

## Use ONLY the Outbox when:

**The work is a direct consequence of a domain event that MUST be delivered.**

The Outbox gives you an **atomicity guarantee**: if the entity was saved, the event will eventually be delivered — even if the process crashes between the `SaveChanges` and the delivery. This is the dual-write problem solved correctly.

### Examples

**✓ Sending a welcome email after registration**

```csharp
// In RegisterCommandHandler:
// 1. Create user in DB
// 2. Write UserRegisteredEvent to outbox_messages IN THE SAME TRANSACTION
// 3. If the server crashes between step 2 and email delivery → Outbox retries
//    If the server crashes between step 1 and step 2 → user is not created, nothing to send

// WRONG with Hangfire:
await _userManager.CreateAsync(user);          // TX 1 committed
await _emailSender.SendAsync(...);             // crash here → email never sent, but user exists
// or
backgroundJobClient.Enqueue<ISendWelcomeEmail>(...); // TX 2 — if this fails, user exists but no email
```

**✓ Notifying other modules about a state change**

```csharp
// Item was created → notify Notifications module
// These MUST be in the same transaction:
_dbContext.Items.Add(item);
_dbContext.OutboxMessages.Add(new OutboxMessage { Type = nameof(ExampleItemCreatedEvent), ... });
await _dbContext.SaveChangesAsync();
// If SaveChanges fails → neither item nor event is written (no phantom events)
```

**✓ Audit trail for billing/compliance events**

Anything where "the event was raised" must be provable because the entity exists.

---

## Use ONLY Hangfire when:

**The work is independent of a domain event and can be scheduled, retried, or monitored.**

### Examples

**✓ Scheduled/recurring jobs**

```csharp
// Cleanup old outbox messages — no domain event triggers this
RecurringJob.AddOrUpdate<CleanupOutboxMessagesJob>(
    "cleanup-outbox",
    job => job.Execute(CancellationToken.None),
    Cron.Weekly());

// Generate a weekly report
RecurringJob.AddOrUpdate<GenerateWeeklyReportJob>(
    "weekly-report",
    job => job.Execute(CancellationToken.None),
    Cron.Weekly(DayOfWeek.Monday, 8));
```

**✓ Long-running operations that must not block the HTTP response**

```csharp
// PDF generation — takes 30 seconds, client should not wait
backgroundJobClient.Enqueue<IGeneratePdfJob>(
    job => job.Execute(resumeId, CancellationToken.None));
// Respond to client immediately with "processing" status
```

**✓ Fire-and-forget where loss is acceptable**

```csharp
// View tracking — if this fails, it's OK; no business impact
backgroundJobClient.Enqueue<ITrackViewJob>(
    job => job.Execute(itemId, visitorIp));
```

**✓ Delayed execution**

```csharp
// Send a reminder 24 hours after registration if email not confirmed
backgroundJobClient.Schedule<ISendConfirmationReminderJob>(
    job => job.Execute(userId),
    TimeSpan.FromHours(24));
```

**✓ Third-party API calls with their own retry logic**

```csharp
// Sync data to external CRM — Hangfire retries on failure
backgroundJobClient.Enqueue<ISyncToCrmJob>(
    job => job.Execute(userId));
```

---

## Use BOTH together when:

**A domain event triggers a long-running or retryable operation.**

The Outbox guarantees delivery of the event. Inside the event handler, Hangfire handles the actual work.

### Pattern: Outbox triggers a Hangfire job

```
Domain event raised
  → Outbox stores it (same TX)
    → IEventHandler<T> receives it (reliable delivery)
      → Enqueues a Hangfire job (actual work)
        → Hangfire runs the job with retries
```

### Example: User registers → welcome email (Outbox) → PDF welcome kit (Hangfire)

```csharp
// IEventHandler<UserRegisteredEvent> in Notifications:
internal sealed class UserRegisteredEventHandler(
    IEmailSender emailSender,
    IBackgroundJobClient backgroundJobClient) : IEventHandler<UserRegisteredEvent>
{
    public async Task HandleAsync(UserRegisteredEvent evt, CancellationToken ct)
    {
        // Step 1 — immediate email (Outbox already guaranteed this runs)
        await emailSender.SendAsync(new EmailMessage(evt.Email, "Welcome!", "...", "<p>...</p>"), ct);

        // Step 2 — enqueue heavy work (Hangfire handles retries and dashboard visibility)
        backgroundJobClient.Enqueue<IGenerateWelcomeKitJob>(
            job => job.Execute(evt.Email, CancellationToken.None));
    }
}
```

### Example: Payment processed → invoice generated → PDF attached

```
PaymentProcessedEvent (Outbox)
  → PaymentProcessedEventHandler
      → emailSender.SendAsync("Your payment was received")   ← immediate
      → Enqueue<IGenerateInvoicePdfJob>(paymentId)          ← async, retryable
```

### When NOT to use both

If the operation is simple and fast (< 1 second), just do it directly in the `IEventHandler<T>`. Adding Hangfire for a trivial DB write is over-engineering.

---

## Decision Flowchart

```
Is the work a consequence of a domain state change
that MUST NOT be lost if the process crashes?
│
├─ YES → Use Outbox
│        │
│        └─ Is the actual work long-running (> 1s),
│           involves a third-party API, or needs retries?
│           │
│           ├─ YES → Outbox (for delivery) + Hangfire (for the work)
│           └─ NO  → Outbox only (do the work inside IEventHandler<T>)
│
└─ NO → Can it tolerate being skipped if the process crashes?
         │
         ├─ YES → Use Hangfire (fire-and-forget)
         │
         └─ Does it need scheduling or a specific time?
            │
            ├─ YES → Use Hangfire (scheduled / recurring)
            └─ NO  → Consider if it needs to be async at all
```

---

## Outbox processing during host shutdown

The recurring `Execute(CancellationToken)` receives Hangfire's runtime shutdown token. It is observed only between messages and module contexts: all consumers of the in-flight message finish, Inbox and Outbox bookkeeping are saved without shutdown cancellation, and leases for the unstarted remainder are cleared for another processor. A pre-cancelled pass claims nothing. Shutdown is not a delivery failure and does not consume a retry; genuine handler failures keep the existing rules. The five-minute claim lease remains the crash-recovery fallback.

This is still at-least-once delivery: an abrupt kill between a side effect and its Inbox mark can redeliver it. Consumers remain idempotent. Explicit worker/host/platform timeouts must allow the entire current message to finish, not all 20 claimed messages. See the [termination budget and unbounded-SMTP advisory](../api-and-platform-operations.md#termination-budget-finish-one-outbox-message-not-the-batch) and [shutdown runbook](../operations/runbooks.md#normal-shutdown-and-abrupt-termination).

## Common Mistakes

### ❌ Using Hangfire for domain events

```csharp
// WRONG — after SaveChanges succeeds, if the process crashes here,
// the user exists but the welcome email is never scheduled
await _userManager.CreateAsync(user);
backgroundJobClient.Enqueue<ISendWelcomeEmailJob>(job => job.Execute(user.Id));
```

Fix: use Outbox. The interceptor writes the event in the same TX as the user row.

### ❌ Using Outbox for scheduled/recurring work

```csharp
// WRONG — there's no domain event that triggers "every Monday at 8am"
// Outbox is not a cron scheduler
```

Fix: use Hangfire `RecurringJob.AddOrUpdate(...)`.

### ❌ Doing heavy work inside IEventHandler<T>

```csharp
// WRONG — IEventHandler runs inside ProcessOutboxMessagesJob
// If PDF generation takes 2 minutes, it blocks ALL outbox message delivery for 2 minutes
internal sealed class ResumePublishedEventHandler : IEventHandler<ResumePublishedEvent>
{
    public async Task HandleAsync(ResumePublishedEvent evt, CancellationToken ct)
    {
        await _pdfGenerator.GenerateAsync(evt.ResumeId, ct); // blocks other messages
    }
}
```

Fix: enqueue a Hangfire job from inside the handler.

### ❌ Forgetting IOutboxContext registration

```csharp
// Your new module has a DbContext that inherits BaseModuleDbContext
// but you forgot this line in AddYourModule():
services.AddScoped<IOutboxContext>(sp => sp.GetRequiredService<YourModuleDbContext>());

// Result: ProcessOutboxMessagesJob never sees your module's events
// The ArchitectureTest OutboxCompletenessTests will catch this at build time
```
