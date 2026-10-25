# Module Communication

Read this guide before adding a cross-module dependency, event, or side effect.

Modules in this architecture communicate in exactly **two ways**. Every other way is wrong.

---

## The Two Allowed Patterns

### Pattern 1 — Async via Outbox (preferred for writes and side effects)

Used when: a module needs to notify another module about something that happened.

```
Aggregate / handler       Outbox                 Target module
        │                    │                         │
        │ SaveChangesAsync() │                         │
        │                    │                         │
        │ domain events ─────┼─ interceptor writes ────┤
        │                    │ OutboxMessage (same TX) │
        │                    │                         │
        │ contract events ───┼─ handler explicitly ────┤
        │                    │ adds OutboxMessage      │
        │                    │ (same TX)               │
        │                    │                         │
        │              [10 seconds later]             │
        │                    │                         │
        │       ProcessOutboxMessagesJob              │
        │       reads OutboxMessage and               │
        │       dispatches to IEventHandler<T>────────►
        │                    │                         │
        │                    │    handler runs in      │
        │                    │    the target module    │
```

Domain events accumulated by tracked aggregates are converted to `OutboxMessage` rows by the save interceptor. Cross-module Contract events must also be written to the Outbox in the transaction that changes the source module's state. Both paths provide the same transactional guarantee; the difference is how the message reaches the Outbox.

**Example: Identity → Notifications (welcome email)**

The current Identity registration flow is a specific implementation of the Contract-event path: `RegisterCommandHandler` creates `UserRegisteredEvent` and explicitly adds `OutboxMessage.Create(...)` to `IdentityModuleDbContext`. Because `UserManager.CreateAsync` and `AddToRoleAsync` save on their own, the handler runs the whole sequence (user, role and both Outbox rows) in one explicit transaction through EF's execution strategy, so they commit atomically or not at all (`RegisterAtomicityTests`). `ForgotPasswordCommandHandler` and the Example module's `CreateItemCommandHandler` currently use the same explicit-enqueue approach for their Contract events. This describes the existing implementation, not a replacement for the domain-event/interceptor contract above.

1. `UserRegisteredEvent` is an immutable record in `Shared/Contracts` marked `[EventTypeName("identity.user-registered")]`, which gives queued messages a stable type key. Time-sensitive code in Modules and `Shared.Domain` obtains UTC time through `TimeProvider`.
2. `ProcessOutboxMessagesJob` later dispatches the event to Notifications. Its `IEventHandler<UserRegisteredEvent>` is marked `[InboxHandlerKey("notifications.user-registered.handler")]`, so Inbox deduplication survives handler renames.
3. The Notifications handler builds the confirmation link and a typed model. `IEmailComposer` renders the module's `.txt.liquid` and `.html.liquid` templates through `ITemplateRenderer`, and `IEmailSender.SendAsync(EmailMessage)` sends one `multipart/alternative` message through the SMTP transport. It remains idempotent because Outbox delivery is at-least-once. See [email templates](../development/email-templates.md).

**Owner → Notifications (document delivery).** An owner saves `DocumentEmailRequestedEvent` (`[EventTypeName("notifications.document-email-requested")]`) in its own Outbox with the business change. This immutable Contracts event carries recipient/message details, `OwnerModule`, `EmailFileReference(FileId, FileName)` references and a login-protected owner `DownloadUrl`, never bytes, storage keys or storage URLs. Only Notifications registers its consumer, with `[InboxHandlerKey("notifications.document-email-requested.handler")]`. It reads Ready files through the optional Shared `IFileAccess` port without referencing the Files assembly. Attachments share a configurable 5 MB total cap; unavailable Files, missing/not-Ready/oversized/unreadable files degrade to one link-only SMTP email. The absolute HTTP(S) link requires owner authorization on download; signed email links are not used. The existing Inbox deduplication applies, with the same at-least-once caveat below. See [document emails with attachments](../development/email-templates.md#document-emails-with-attachments).

**Several consumers of one event.** `ProcessOutboxMessagesJob` delivers each message to every registered `IEventHandler<T>`, so any number of modules can react to the same Contracts event; each registers its own handler with a unique `[InboxHandlerKey]`.

- Handlers run in ordinal key order but must not depend on it.
- Each handler gets its own DI scope. It must persist its own changes (a handler that modifies a `DbContext` calls `SaveChangesAsync` itself); the job only records Outbox bookkeeping and the Inbox mark.
- If a handler throws, the others still run. The message is retried (up to three passes); a retry skips handlers already recorded in the Inbox, so a failing handler never causes a successful one to run again. After the third failing pass the message is dead-lettered and `outbox_messages.error` records only exception types and counts.
- Credential fields are redacted only once the message reaches its terminal state.
- Delivery remains at-least-once: a crash between a handler finishing and its Inbox mark can still re-run that handler, so every handler stays idempotent.

---

### Pattern 2 — Sync via Public Interface (for reads only)

Used when: one module needs to READ data from another module synchronously, in the same request.

```
Consuming module          Shared/Application         Producing module
      │                         │                         │
      │  IUserManagementService │                         │
      │  (defined here)         │                         │
      │◄────────────────────────│                         │
      │                         │         implements      │
      │                         │◄────────────────────────│
      │                         │                         │
      │  calls GetAllUsersAsync │                         │
      │─────────────────────────────────────────────────►│
      │◄─────────────────────────────────────────────────│
      │  returns List<UserDto>  │                         │
```

**Example: Administration → Identity (list all users)**

```csharp
// 1. In Shared/Application/Ports/IUserManagementService.cs:
public interface IUserManagementService
{
    Task<IReadOnlyList<UserDto>> GetAllUsersAsync(CancellationToken ct = default);
}

// 2. In Identity module — UserManagementService.cs:
internal sealed class UserManagementService(
    UserManager<ApplicationUser> userManager,
    IdentityModuleDbContext dbContext) : IUserManagementService
{
    public async Task<IReadOnlyList<UserDto>> GetAllUsersAsync(CancellationToken ct = default)
    {
        var users = await userManager.Users.AsNoTracking().ToListAsync(ct);

        // 2 queries, no N+1
        var userRoles = await dbContext.UserRoles
            .Join(dbContext.Roles, ur => ur.RoleId, r => r.Id,
                (ur, r) => new { ur.UserId, RoleName = r.Name! })
            .ToListAsync(ct);

        var rolesByUser = userRoles.GroupBy(x => x.UserId)
            .ToDictionary(g => g.Key, g => g.Select(x => x.RoleName).ToList());

        return users.Select(u => new UserDto(
            u.Id, u.Email!, u.UserName!,
            rolesByUser.GetValueOrDefault(u.Id, [])
        )).ToList();
    }
}

// 3. In GetAllUsersQueryHandler (Administration module):
internal sealed class GetAllUsersQueryHandler(IUserManagementService userManagementService)
    : IQueryHandler<GetAllUsersQuery, IReadOnlyList<UserDto>>
{
    public async Task<ErrorOr<IReadOnlyList<UserDto>>> Handle(
        GetAllUsersQuery query, CancellationToken ct)
    {
        var users = await userManagementService.GetAllUsersAsync(ct);
        return users.ToErrorOr();
    }
}
```

---

<!--#if (IncludePdf)-->
## PDF generation as an owner/Files collaboration

With `--include-pdf`, this workflow combines both allowed patterns without introducing a module reference:

| Step | Boundary and responsibility |
|---|---|
| Request | Owner saves `FileGenerationRequestedEvent` in **its own Outbox** with the business change. Only opaque owner/template references and a stable idempotency key travel; no model or HTML. |
| Enqueue | Files' `[InboxHandlerKey]` request handler persists/reuses Pending metadata, then enqueues `GenerateFileJob` with only the file id. Duplicate enqueues are safe through persisted claims. |
| Model read | The job invokes the owner's read-only `IPdfModelProvider<TModel>` through Shared ports. The owner authorizes/scopes lookup and chooses live versus snapshot data; Files never reads its schema. |
| Generate | Files renders the owner's `IPdfTemplate` through Fluid and internal Gotenberg and saves bytes through `IFileStorage`. Heavy work stays out of Outbox dispatch. |
| Complete | Files saves Ready/terminal-failure state and `FileReadyEvent`/`FileGenerationFailedEvent` in its own Outbox. Owner handlers persist idempotent business updates. |
| Download | Owner authorizes the caller, then uses read-only `IFileAccess`. Files has no public download endpoint; Local returns no temporary URL, so the owner streams. |

Ports live in `Shared/Application/Ports`, events in `Shared/Contracts/Events`. No owner references the Files assembly or concrete renderer. See [Files and PDF](../development/files-and-pdf.md) for the sequence and test-owner example, and [Outbox vs Hangfire](outbox-vs-hangfire.md) for why both mechanisms are needed.

<!--#endif-->
<!--#if (SampleEnabled)-->
### Working owner reference: Certificates

The optional [Certificates sample](../development/samples-certificates.md) composes both patterns end to end: its own transaction requests generation, Files completion returns through Outbox, and the owner atomically marks Ready and queues `DocumentEmailRequestedEvent`. Notifications attaches the PDF within `SmtpSettings:AttachmentMaxBytes` or sends the login-protected owner link. Download authorization remains in Certificates before `IFileAccess`; no module references another module's assembly. See [ADR 0005](../decisions/0005-samples-certificates.md).

<!--#endif-->
## Registering a New Cross-Module Interface

When you create `IMyService` in `Shared/Application/Ports/`:

```csharp
// 1. Define in Shared/Application/Ports/IMyService.cs
public interface IMyService
{
    Task<IReadOnlyList<MyDto>> GetSomethingAsync(CancellationToken ct = default);
}

// 2. Implement in the owning module
internal sealed class MyService(...) : IMyService { ... }

// 3. Register in the owning module's AddXxxModule():
services.AddScoped<IMyService, MyService>();

// 4. Inject in the consuming module's handler (no DI registration needed there)
internal sealed class MyHandler(IMyService myService) : IQueryHandler<MyQuery, MyResult>
{ ... }
```

---

## What Is FORBIDDEN

### ❌ Direct DbContext injection across modules

```csharp
// WRONG — Administration injecting Example's DbContext
internal sealed class GetAllItemsQueryHandler(ExampleModuleDbContext dbContext) { ... }

// WHY: breaks module boundaries; Administration now depends on Example's internal types
// FIX: expose IItemAdminService from Example, inject that interface
```

### ❌ Calling another module's handler directly

```csharp
// WRONG — Identity handler calling Example's handler
internal sealed class RegisterCommandHandler(
    ICommandHandler<CreateItemCommand, CreateItemResponse> itemHandler) // ← FORBIDDEN
{ ... }

// WHY: bypasses the decorator pipeline; creates hidden coupling
// FIX: raise a domain event and let Example react asynchronously
```

### ❌ Joining across schemas in EF

```csharp
// WRONG — joining identity and example schemas
var result = from u in identityDbContext.Users
             join i in exampleDbContext.Items on u.Id equals i.UserId
             select ...;

// WHY: creates invisible coupling between modules; schema renames break silently
// FIX: use two separate queries and join in memory, or expose a cross-module interface
```

### ❌ Sharing domain types between modules

```csharp
// WRONG — Notifications importing Example's domain type
using ModularMonolith.Modules.Example.Domain;  // ← FORBIDDEN in another module

// WHY: tight coupling; if Example changes Item, Notifications breaks
// FIX: put shared data in Shared/Contracts (records only, no logic)
```

### ❌ Putting business logic in Shared/Contracts

```csharp
// WRONG — event with a method
public sealed record UserRegisteredEvent(string Email)
{
    public string GetConfirmationLink(string baseUrl) => ...; // ← FORBIDDEN
}

// WHY: events are data, not behavior; handlers decide what to do with the data
// FIX: move the link-building logic to the handler in Notifications
```

---

## Decision Guide: Which Pattern to Use?

| Scenario | Pattern | Reason |
|----------|---------|--------|
| Module A writes something, Module B needs to react | **Outbox (async)** | Decoupled, transactional guarantee |
| Module A needs data from Module B in the same request | **Interface (sync)** | Latency matters, no side effects |
| Module A needs to WRITE to Module B's data | **Forbidden** | Modules own their own data |
| Module A needs to notify multiple modules | **Outbox (async)** | Each module registers its own `IEventHandler<T>` |
| Admin needs to read ALL data across user boundaries | **Interface (sync)** + `IgnoreQueryFilters` in owner module | Owner module controls bypass |
