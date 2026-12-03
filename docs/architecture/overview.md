# Architecture Overview

This guide explains the module boundaries and shared components enforced by the repository contract.
For code-backed interactive maps of the host, request pipeline, communication and schemas, see [Architecture diagrams](diagrams/README.md).

## What is this?

A **Modular Monolith** — a single deployable unit organized as independent modules with strict boundary enforcement. It gives you the simplicity of a monolith (one database, one deployment, no distributed systems overhead) while imposing the discipline of microservices (explicit contracts, no shared state, bounded contexts).

```
┌─────────────────────────────────────────────────────────────────────┐
│  API Host (ASP.NET Core 10)                                         │
│  ┌──────────┐  ┌──────────────┐  ┌───────────────┐  ┌──────────┐  │
│  │ Identity │  │ Notifications│  │ Administration│  │ Example* │  │
│  │ Module   │  │ Module       │  │ Module        │  │ Module   │  │
│  └────┬─────┘  └──────┬───────┘  └───────┬───────┘  └─────┬────┘  │
│       │               │                  │                 │        │
│  ─────┼───────────────┼──────────────────┼─────────────────┼─────  │
│       │         Shared Kernel            │                 │        │
│  ┌────▼──────────────────────────────────▼─────────────────▼────┐  │
│  │  Shared/Domain  │  Shared/Application  │  Shared/Contracts   │  │
│  └───────────────────────────────────────────────────────────────┘  │
│  ┌──────────────────────────────────────────────────────────────┐   │
│  │  Shared/Infrastructure (IOutboxContext, BaseModuleDbContext, │   │
│  │  ProcessOutboxMessagesJob, CleanupOutboxMessagesJob, Redis)  │   │
│  └──────────────────────────────────────────────────────────────┘   │
└─────────────────────────────────────────────────────────────────────┘
              │                                        │
         PostgreSQL                                  Redis
    (one schema per module)                      (cache + idempotency)

* Example module is optional (--ExampleModule false)
```

---

## Layer Responsibilities

### Shared/Domain
**What**: Primitives that belong to no single module. Never changes.

| Type | Purpose |
|------|---------|
| `Entity<TId>` | Base for all aggregate roots. Holds domain events, equality-by-Id. |
| `IDomainEvent` / `DomainEvent` | Marker + base record for domain events. |
| `IHasDomainEvents` | Exposes domain event accumulation (used by interceptor). |
| `IAuditable` | `CreatedAt` / `UpdatedAt` read-only properties. Set by infrastructure. |
| `IUserOwned` | `UserId` property. Drives `UserIsolation` query filter. |

**Rule**: Zero EF Core. Zero Application references. Pure C# records and interfaces.

---

### Shared/Application
**What**: Contracts and building blocks that all modules depend on.

| Type | Purpose |
|------|---------|
| `ICommand<T>` / `IQuery<T>` | CQRS marker interfaces. |
| `ICommandHandler<,>` / `IQueryHandler<,>` | Handler contracts. |
| `ISkipAudit` | Opt-OUT marker for the Audit decorator. Audit is default-on; only commands implementing this interface suppress the audit row. Auditing is best effort: it runs after the command commits, uses `CancellationToken.None`, and a failing audit store is logged (exception type only) without changing the command result.  |
| `ICacheableQuery<T>` | Opt-in marker for cacheable queries. Activates the Cache decorator. |
| `ICurrentUser` | Port — reads identity from HttpContext. Identity implements it. |
| `ICacheService` | Port — cache abstraction. Infrastructure implements it (Singleton). |
| `IUserManagementService` | Port — Identity implements, Administration consumes. |
| `IItemAdminService` | Port — Example implements, Administration consumes. |
| Command decorators | `Audit → Logging → Validation → Handler` pipeline. |
| Query decorators | `Cache → Logging → Handler` (cacheable) or `Logging → Handler` (standard). |
| `CursorHelper` | Base64 cursor encoding/decoding for pagination. |
| `PagedResult<T>` | Wrapper for paginated responses (`Items` + `NextCursor`). |

**Rule**: No EF Core. No HTTP. Only abstractions and pure logic.

---

### Shared/Infrastructure
**What**: Technical concerns shared across all modules.

| Component | Purpose |
|-----------|---------|
| `IOutboxContext` | Interface ANY DbContext implements to join the Outbox. |
| `BaseModuleDbContext` | Default base for modules without inheritance constraints. |
| `ConvertDomainEventsToOutboxMessagesInterceptor` | Drains domain events → `OutboxMessage` rows in the same TX. Prefers `[EventTypeName]` alias over `AssemblyQualifiedName`. |
| `ProcessOutboxMessagesJob` | Hangfire job: dispatches outbox messages to `IEventHandler<T>`. Checks inbox before dispatch (effectively-once). |
| `CleanupOutboxMessagesJob` | Hangfire job: deletes processed rows older than 7 days. |
| `IInboxService` / `InboxService` | Deduplication layer for event handlers. `(MessageId, HandlerType)` composite PK. |
| `InboxMessage` | Entity stored in `shared.inbox_messages`. Key can be stabilized with `[InboxHandlerKey]`. |
| `SharedAuditDbContext` | Shared schema DbContext. Owns `audit_logs` and `inbox_messages`. |
| `RedisCacheService` | `ICacheService` implementation (Singleton). |
| `ITemplateRenderer` implementation (`Templating/`) | Fluid-based renderer: explicit model registration, no includes, bounded execution, HTML-encoded or raw text output. Port lives in `Shared/Application/Ports`; modules must not reference `Fluid`. |
| `CorsExtensions` | CORS policy — fail-secure: empty `Cors:AllowedOrigins` blocks all cross-origin requests. |

---

### Shared/Contracts
**What**: Cross-module event records. The ONLY types modules share with each other.

```
Shared/Contracts/Events/
├── UserRegisteredEvent.cs
├── PasswordResetRequestedEvent.cs
├── EmailConfirmationRequestedEvent.cs
└── ExampleItemCreatedEvent.cs   ← excluded when --ExampleModule false
```

**Rule**: Only records (immutable). No logic. No module-private types.

---

## Module Responsibilities

| Module | Data ownership | Collaboration |
|---|---|---|
| Identity | `identity` schema | Authentication and owner-provided user reads; emits notification events. |
| Notifications | Stateless | Consumes events and sends email. |
| Administration | No module DbContext | Reads owner-provided public interfaces. |
| Example (optional) | `example` schema | Reference business slice. |
<!--#if (IncludePdf)-->
| Files (optional, `--include-pdf`) | `files` schema | Generates PDFs from owner-defined templates/models; exposes owner-authorized reads through `IFileAccess`. |
<!--#endif-->

### Identity
Full authentication: Register, Login, Logout, RefreshToken, GetCurrentUser, ForgotPassword, ResetPassword, ConfirmEmail, ResendConfirmation.

- Owns `identity` PostgreSQL schema
- `IdentityModuleDbContext : IdentityDbContext<ApplicationUser>, IOutboxContext`
- Implements `ICurrentUser`, `IUserManagementService`
- Raises `UserRegisteredEvent`, `PasswordResetRequestedEvent`, `EmailConfirmationRequestedEvent` → Outbox
- Does NOT call `IEmailSender` directly — emails go via Notifications

### Notifications
Event-driven email delivery. Stateless — no DbContext.

- Consumes Outbox events from Identity via `IEventHandler<T>`
- Owns module-level `IEmailSender` and `IEmailComposer` (never exposed to other modules)
- Builds one `multipart/alternative` `MimeMessage` per email from Liquid templates ([email templates](../development/email-templates.md))
- Implementations: `MimeEmailSender` over `SmtpMimeMessageTransport` (prod), `FakeEmailSender` (tests)

### Administration
Cross-module read access with elevated permissions.

- No DbContext — reads via `IUserManagementService` and `IItemAdminService`
- `GET /api/v1/admin/users` — all users, cursor-paginated, results cached 5 min (`GetAllUsersQuery` implements `ICacheableQuery`)
- `GET /api/v1/admin/items` — all items bypassing `UserIsolation` filter, cursor-paginated
- Demonstrates `IgnoreQueryFilters(["UserIsolation"])` in executable code

### Example *(optional)*
A reference business slice. Remove when you understand the patterns.

- `Item` entity: CQRS, named filters (UserIsolation + SoftDelete), cursor pagination, fire-and-forget, feature flags, Outbox

<!--#if (IncludePdf)-->
### Files *(optional)*

Enabled with `--include-pdf`; owns `FileRecord`, `FilesModuleDbContext`, `files.file_records` and `files.outbox_messages`. It participates in Outbox dispatch through `IOutboxContext`, the DI interceptor and resilient Npgsql registration, with a module-owned migration.

- Consumes reference-only `FileGenerationRequestedEvent` from the owner's Outbox. A lightweight handler persists/reuses Pending metadata and enqueues only the file id in Hangfire.
- `GenerateFileJob` claims work using xmin and a Processing lease, asks the owner's `IPdfModelProvider`, renders its `IPdfTemplate` through Fluid and internal Gotenberg, then saves through `IFileStorage`.
- Commits Ready/terminal-failure state with `FileReadyEvent`/`FileGenerationFailedEvent` in its own Outbox. A valid Ready object is reused without another event.
- Exposes only the read-only `IFileAccess` port, not a public endpoint. The owner authorizes every download and scopes every model lookup; Files never references a business module.

The compact diagrams above omit this optional module. See [Files and PDF](../development/files-and-pdf.md) for its sequence, state transitions, startup requirements and limits, and [ADR 0004](../decisions/0004-files-module-and-pdf-generation.md) for rationale.

<!--#endif-->
---

## Data Flow

### Normal request (user creates an item)

```
HTTP POST /api/v1/items
  │
  ├─ Authentication middleware (validates JWT, populates ICurrentUser)
  ├─ Rate limiter
  ├─ Idempotency middleware (checks Redis cache)
  │
  └─ CreateItemEndpoint.MapEndpoint()
       │ injects ICommandHandler<CreateItemCommand, CreateItemResponse>
       │
        └─ [Logging decorator]
             └─ [Validation decorator]  ← runs FluentValidation
                  └─ [Audit decorator]  ← writes to audit_logs by default (skip only if ISkipAudit)
                       └─ CreateItemCommandHandler
                           │  creates Item.Create(name, userId)
                           │  ↳ raises ItemCreatedDomainEvent (internal)
                           │  ↳ adds ExampleItemCreatedEvent to outbox
                           │
                           └─ SaveChangesAsync()
                                └─ ConvertDomainEventsToOutboxMessagesInterceptor
                                     serializes domain events → OutboxMessage rows
                                     (same database transaction as the Item row)
```

### Outbox delivery (10 seconds later)

```
ProcessOutboxMessagesJob (Hangfire, every 10s)
  │
  ├─ GetServices<IOutboxContext>()  → [IdentityModuleDbContext, ExampleModuleDbContext]
  │
  ├─ FOR EACH context:
  │    UPDATE outbox_messages SET locked_until_utc = now + 5 min   ← claim: other processors skip leased rows
  │    WHERE id IN (SELECT id FROM outbox_messages
  │                 WHERE processed_on_utc IS NULL AND (locked_until_utc IS NULL OR locked_until_utc < now)
  │                 ORDER BY occurred_on_utc ASC LIMIT 20
  │                 FOR UPDATE SKIP LOCKED)
  │    RETURNING *                                              ← lease cleared at the end of the pass
  │
  └─ FOR EACH message:
       ResolveEventType(message.Type)          ← [EventTypeName] alias first, then Type.GetType fallback
         → resolve IEventHandler<T>
       IInboxService.IsProcessedAsync()        ← skip if already handled (idempotency)
       handler.HandleAsync(event)
         └─ ExampleItemCreatedEventHandler: logs "item created"
       IInboxService.MarkProcessedAsync()      ← ON CONFLICT DO NOTHING
       mark processed_on_utc = NOW()
```

### Cross-module sync read (admin reads all items)

```
HTTP GET /api/v1/admin/items
  │
  └─ GetAllItemsQueryHandler
       │ injects IItemAdminService
       │
       └─ ItemAdminService (in Example module)
            dbContext.Items
              .IgnoreQueryFilters(["UserIsolation"])  ← bypass user isolation
              .AsNoTracking()
              .Where(i => i.DeletedAt == null)        ← SoftDelete still enforced manually
              .OrderByDescending(i => i.CreatedAt)
              .ProjectToType<ItemAdminDto>()
              .ToListAsync()
```

---

## Database Layout

Each module owns its own PostgreSQL schema — cross-schema joins are FORBIDDEN.

```
PostgreSQL
├── identity schema
│   ├── asp_net_users
│   ├── asp_net_roles
│   ├── asp_net_user_roles
│   ├── refresh_tokens
│   └── outbox_messages
│
├── example schema
│   ├── items
│   └── outbox_messages
│
└── shared schema
    ├── audit_logs
    └── inbox_messages          ← deduplication; (message_id, handler_type) PK
```

---

## Technology Stack

| Layer | Technology | Version |
|-------|-----------|---------|
| Runtime | .NET / ASP.NET Core | 10 |
| ORM | EF Core + Npgsql | 10.0.x |
| Auth | ASP.NET Identity + JWT Bearer | 10.0.x |
| Cache | StackExchange.Redis | 3.x |
| Background jobs | Hangfire + PostgreSQL storage | 1.8.x |
| Email | MailKit/MimeKit (SMTP), Fluid templates, MJML (build time) | 4.x / 2.x / 5.x |
<!--#if (IncludePdf)-->
| PDF generation (optional) | Internal Gotenberg Chromium service, uploaded HTML/assets | 8.38.1-chromium, version + digest pinned |
<!--#endif-->
| Observability | OpenTelemetry + Serilog | 1.15.x |
| Mapping | Mapster | 10.x |
| Feature flags | Microsoft.FeatureManagement | 4.x |
| API docs | Scalar + ASP.NET Core OpenAPI | 2.x / 10.x |
| API versioning | Asp.Versioning.Http (URL segment) | 10.2.x |
| Dev orchestration | .NET Aspire | 9.3 |
| Unit tests | xUnit + NSubstitute + FluentAssertions | — |
| Integration tests | Testcontainers (pg:17, redis:7) + WAF | — |
| Architecture tests | NetArchTest.Rules | 1.3.x |
| Versioning | GitVersion (automatic semver) | 6.x |
| Git hooks | Husky.Net | 0.9.x |
