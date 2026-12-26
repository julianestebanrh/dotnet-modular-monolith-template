# ModularMonolith Technical Contract

This always-loaded contract contains the invariants that are easiest to break. Read the linked guide before changing the corresponding area. The complete documentation map is [docs/README.md](docs/README.md).

## Optional memory and skills

- Persistent-memory systems and skills are optional accelerators, not prerequisites for working in this repository.
- When they are unavailable, continue from repository evidence. Ask the user only when an unresolved historical decision blocks safe work.
- Skills are tool-dependent; do not assume universal automatic skill discovery.
- No critical project rule may exist only in a skill.

## Extending the template

Keep universal rules in this `AGENTS.md` and tests/CI, detailed guidance in `docs/`, reusable workflows in [`.agents/skills/`](.agents/skills/README.md), and historical architectural rationale in [`docs/decisions/`](docs/decisions/README.md). This file remains the portable rule and context entry point; see [working with agents](docs/ai/working-with-agents.md) for details.

## Read before changing

| Change | Read first |
|---|---|
| Module boundaries, events, Outbox, Inbox, or notifications (document emails use `DocumentEmailRequestedEvent`, never direct email sends from owners) | [docs/architecture/module-communication.md](docs/architecture/module-communication.md), [docs/architecture/outbox-vs-hangfire.md](docs/architecture/outbox-vs-hangfire.md) |
| DbContexts, EF mappings, filters, retries, or migrations | [docs/development/persistence-and-migrations.md](docs/development/persistence-and-migrations.md) |
| Authentication, authorization, tokens, headers, proxies, or rate limits | [docs/development/identity-and-security.md](docs/development/identity-and-security.md) |
| Mapping, time, caching, pagination, or background side effects | [docs/development/application-patterns.md](docs/development/application-patterns.md) |
| Endpoints, Aspire, Docker, CI, releases, or deployment | [docs/api-and-platform-operations.md](docs/api-and-platform-operations.md) |
| Stored files, `IFileStorage`, or object-storage settings | [docs/development/file-storage.md](docs/development/file-storage.md) |
<!--#if (IncludePdf)-->
| Files module, PDF templates, generation, or access | [docs/development/files-and-pdf.md](docs/development/files-and-pdf.md) |
<!--#endif-->
<!--#if (SampleEnabled)-->
| Certificates sample, owner PDF requests, completion, or document delivery | [docs/development/samples-certificates.md](docs/development/samples-certificates.md), [docs/decisions/0005-samples-certificates.md](docs/decisions/0005-samples-certificates.md) |
<!--#endif-->
| Email bodies, templates, or SMTP settings | [docs/development/email-templates.md](docs/development/email-templates.md) |
| NuGet packages or build properties | [docs/development/dependency-management.md](docs/development/dependency-management.md) |
| Test infrastructure or asynchronous assertions | [docs/development/testing.md](docs/development/testing.md) |
| Architecture rationale and forbidden shortcuts | [docs/architecture/overview.md](docs/architecture/overview.md), [docs/architecture/misuse-guide.md](docs/architecture/misuse-guide.md) |

## Non-negotiable module boundaries

- Every module owns its `DbContext` and PostgreSQL schema. Never join module schemas through EF.
- Modules never reference another module assembly. For collaboration with another module they may use only `Shared/Contracts` and `Shared/Application` ports; this does not restrict ordinary technical dependencies on `Shared/Domain` or `Shared/Infrastructure` (Outbox, Inbox, storage and similar adapters). `ModuleBoundaryTests` checks every ordered pair of modules and fails when a module directory is missing from its list.
- Cross-module writes and side effects travel through a domain event and the Outbox. Synchronous cross-module calls are read-only public interfaces in `Shared/Application`.
- Architecture tests enforce these boundaries; a passing build is required evidence that a new module respects them.

### IOutboxContext is the universal seam

Outbox participation is defined by `IOutboxContext`, never by a base class. C# has no multiple inheritance: Identity must inherit `IdentityDbContext`, so it cannot inherit `BaseModuleDbContext`.

```csharp
public interface IOutboxContext
{
    DbSet<OutboxMessage> OutboxMessages { get; }
    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}
```

- Ordinary module contexts inherit `BaseModuleDbContext : DbContext, IOutboxContext`.
- `IdentityModuleDbContext` inherits `IdentityDbContext<...>, IOutboxContext` directly.
- Register every participating context: `services.AddScoped<IOutboxContext>(sp => sp.GetRequiredService<YourModuleDbContext>());`.
- Both Outbox jobs must resolve `GetServices<IOutboxContext>()`, never `GetServices<BaseModuleDbContext>()`. `OutboxCompletenessTests` catches missing registrations.

### Outbox and notifications contract

- The interceptor writes domain events to `OutboxMessage` in the same transaction as the aggregate.
- `ProcessOutboxMessagesJob` runs every 10 seconds (`*/10 * * * * *`), claims each batch with one `UPDATE ... FOR UPDATE SKIP LOCKED ... RETURNING` that writes a five-minute `locked_until_utc` lease (cleared at the end of the pass, expiring if the processor dies), processes FIFO per context (`OccurredOnUtc`), and on failure writes an exponential backoff into `locked_until_utc` (`Outbox` options: 10 attempts, 10 s doubling to 15 min). An exhausted, unknown-type or empty message is dead-lettered (`DeadLetteredOnUtc` plus `ProcessedOnUtc`) and replayed only through `IOutboxDeadLetterService` (Administration endpoints, `outbox:manage`); never edit Outbox rows by hand.
- The interceptor stamps each Outbox row with the current W3C `traceparent`; the processor continues that trace (`ModularMonolith.Outbox` source, one span per message and per handler). Never put payload data or exception messages in span tags.
- One Outbox message is dispatched to every registered `IEventHandler<T>`, in ordinal `[InboxHandlerKey]` order; handlers must not depend on that order. Each handler runs in its own DI scope and persists its own work. A failing handler does not stop the others: the message's `RetryCount` rises once per pass, and a retry re-runs only handlers absent from the Inbox. `[InboxHandlerKey]` values must be unique (`OutboxCompletenessTests`); duplicate keys on one message fail the message rather than silently skipping a handler.
- Credential fields marked `[OutboxEncrypted]` are encrypted when the Outbox row is saved (`Outbox:EncryptSensitiveFields`, default `true`), decrypted before dispatch and redacted after the message is processed or dead-lettered. `OutboxMessage.Error` stores only the exception type and attempt, never `ex.ToString()`. See [persistence and migrations](docs/development/persistence-and-migrations.md).
- `CleanupOutboxMessagesJob` runs weekly and deletes delivered rows older than seven days and dead letters older than `Outbox:DeadLetterRetentionDays` (30).
- `CleanupInboxMessagesJob` runs weekly and deletes Inbox markers older than 30 days; a marker only matters while its Outbox message can still be redelivered.
- Identity registration and password flows raise Contracts events; Notifications consumes them through `IEventHandler<T>` and calls `IEmailSender.SendAsync`.
- Owners request document email through `DocumentEmailRequestedEvent` in their own Outbox. Only Notifications attaches Ready/readable files through Shared `IFileAccess`, up to the combined `SmtpSettings:AttachmentMaxBytes` limit (default 5 MB); otherwise it sends the login-protected owner link. Never pass bytes or storage keys/URLs in the event.
- Email bodies are rendered from `.txt.liquid` and compiled `.html.liquid` templates through `ITemplateRenderer`; modules never reference `Fluid`, never edit compiled HTML by hand, and never log rendered bodies or links that carry tokens. See [email templates](docs/development/email-templates.md).
- `IEmailSender` belongs to `Notifications/Application`; only Notifications may inject it. Use MailKit's `MailKit.Net.Smtp.SmtpClient`, never `System.Net.Mail.SmtpClient`.
- Outbox delivery is at-least-once. Inbox deduplication helps, but handlers remain idempotent because a crash between handling and inbox commit can redeliver.

See [module communication](docs/architecture/module-communication.md) for allowed interaction patterns and [Outbox vs Hangfire](docs/architecture/outbox-vs-hangfire.md) before choosing deferred work.

## Required compatibility and audit markers

These markers are not optional annotations; they preserve stored-message compatibility and prevent secret disclosure.

| When adding | Required marker | Why / CI evidence |
|---|---|---|
| A Contracts event | `[EventTypeName("module.noun")]` | Stores a stable alias instead of an `AssemblyQualifiedName`; `OutboxCompletenessTests.AllContractEvents_MustHaveEventTypeNameAttribute` enforces it. Legacy type resolution remains a fallback only. |
| An `IEventHandler<T>` | `[InboxHandlerKey("module.noun.handler")]` | Keeps the inbox deduplication key stable across handler renames; `OutboxCompletenessTests.AllEventHandlers_MustHaveInboxHandlerKeyAttribute` enforces it. |
| A credential-shaped Contracts event property (`Token`, `Secret`, `Password`) | `[property: OutboxEncrypted]` | Stores the value as `enc:v1:` Data Protection ciphertext in `outbox_messages.content` and replaces it with `[redacted]` once the message is processed; `OutboxSafetyTests` enforces it. |
| A credential-shaped command property | `[property: SensitiveData]` | Default audit logging serializes commands to `shared.audit_logs`; `AuditSafetyTests.CommandProperties_WithCredentialNames_MustCarrySensitiveDataAttribute` blocks plaintext credentials. |

`SensitiveDataRedactor` does not recurse: sensitive nested command values are unsafe until the redactor is made recursive. `ISkipAudit` disables these protections and no command implements it; `AuditSafetyTests.NoCommand_ShouldImplementISkipAudit` enforces that empty set. See [identity and security](docs/development/identity-and-security.md).

## Security summary — do not weaken

Read [docs/development/identity-and-security.md](docs/development/identity-and-security.md) before changing any identity or HTTP security code. In particular:

- Data Protection keys are persisted in `shared.data_protection_keys` under a fixed application name; protect them at rest in Production with `DataProtection:KeyProtection:CertificatePath`. Email-confirmation tokens live 15 minutes and password-reset tokens 60 minutes (`IdentityTokens`), with independent providers.
- Never store JWT secrets in `appsettings.json`; startup validates JWT configuration and `ClockSkew` remains zero. Rotate keys through `JwtSettings:PreviousSecrets` (validation-only), never by relaxing signature validation.
- Preserve generic and timing-equalized authentication failures. Never turn password reset or logout behavior into an account/token oracle.
- Refresh token reuse and natural expiry are separate branches: reuse revokes the token family; expiry rejects only that token.
- Logout revokes the caller's access-token `jti` and only revokes a refresh token owned by that caller.
- Production requires a trusted forwarded-header proxy/network configuration and an HTTPS `AppSettings:BaseUrl`; do not add a silent bypass.
- Authorization is deny-by-default (`FallbackPolicy` requires an authenticated user). A public endpoint needs `.AllowAnonymous()` plus an entry in `DenyByDefaultAuthorizationTests.ExpectedAnonymousRoutes`; never weaken the fallback.
- HSTS stays excluded from Development. Rate limits and forwarded headers are coupled security controls.

## Core implementation rules

- Use `TimeProvider` in handlers and pass `DateTime utcNow` into Domain methods. `DateTime.UtcNow` is forbidden in Modules, Shared.Domain and Shared.Infrastructure; `DomainPurityTests.ModuleAndDomainCode_ShouldNotUseDateTimeUtcNow` enforces it.
- Endpoint routes are relative because `MapEndpoints()` provides `api/v{version:apiVersion}`. Do not duplicate the prefix.
- `ICommand<TResult>` and `IQuery<TResult>` return `ErrorOr<TResult>`; expected failures return `Error.Validation`, `Error.NotFound`, and related errors rather than exceptions.
- Endpoints implement `IEndpoint`; `AddEndpoints(Assembly)` scans them and naming tests require sealed `*Endpoint` types.
- `ICacheService` is Singleton. `ICurrentUser` is Scoped. Their lifetimes are enforced by `RegistrationTests`.
- Audit timestamps are set during `SaveChangesAsync`; do not assert them on a newly created, unsaved entity.

### Persistence guardrails

- Every entity has one Infrastructure `IEntityTypeConfiguration<T>` using Fluent API; Domain has no data annotations.
- Add a private parameterless constructor to factory-created entities for EF materialization.
- No lazy loading. Use explicit `Include` or a projection; read-only handlers use `AsNoTracking()`.
- Name independent query filters and bypass only the required one: `IgnoreQueryFilters(["UserIsolation"])`. Parameterless `IgnoreQueryFilters()` disables every filter.
- `IdentityModuleDbContext.OnModelCreating` calls `base.OnModelCreating(modelBuilder)` first.
- Resolve the domain-event interceptor from DI and register it through `AddInterceptors(...)`, not `OnConfiguring`.
- Every module's Npgsql options use `EnableRetryOnFailure()`. A future manual transaction spanning multiple saves must run through EF's execution strategy.
- Migrations are module-owned and forward-only after any deployment. Review generated SQL; correct shipped history only with a new compensating migration.

### Application and endpoint guardrails

- Use `ProjectTo<TDto>()` before materialization for `IQueryable` projections; use `Adapt<TDto>()` only after materialization.
- Fire-and-forget work is only for loss-tolerant effects: return `void`, create an async DI scope, log and swallow exceptions, and never await it at the call site.
- Cursor lists sort by `CreatedAt DESC, Id DESC`, take `pageSize + 1`, and return `NextCursor = null` on the final page. Never add a count query merely to detect a next page.
- Cache with `ICacheableQuery<TResult>` and `AddCachedQueryHandler`; cache keys are globally unique and never shared across users. Invalidate affected entries after writes.
- Cache hits bypass logging and the handler (`Cache → Logging → Handler`). Use cache only where bounded staleness is safe.
- Redis is cache-only: query caching and legacy idempotency replay use the keyed best-effort cache. Access-token revocations live in Identity PostgreSQL, commit with refresh revocation and are checked per request; never use cache fallback for authentication.
- Do not inject a DbContext or another handler into an endpoint/handler. This bypasses decorators and creates hidden coupling.
- Commands never carry caller-controlled `UserId`; get identity from `ICurrentUser`.

### Outbox delivery checklist

When adding a new module that persists events:

- [ ] Give it its own schema and DbContext.
- [ ] Implement/register `IOutboxContext`.
- [ ] Wire the domain-event interceptor through DI.
- [ ] Add its migration and startup migration path.
- [ ] Add architecture tests that protect its boundaries.

When adding a cross-module event:

- [ ] Put an immutable record in `Shared/Contracts`, with no business logic.
- [ ] Add `[EventTypeName]` before events can be queued.
- [ ] Persist it atomically through the Outbox: domain events via the interceptor; Contract events emitted by a handler via `dbContext.Enqueue(event, utcNow)` (`OutboxContextExtensions`) in the same transaction; handlers never reference `OutboxMessage` (`OutboxEnqueueTests`).
- [ ] Handle it in the receiving module with `[InboxHandlerKey]` and idempotent behavior.
- [ ] Register the handler in its owning module only.

### Testing guardrails

- Integration tests use one Testcontainers fixture collection: `postgres:17-alpine`, `redis:7-alpine`, migrations, and `WebApplicationFactory<Program>`.
- There is no database reset between tests. Generate unique emails and user IDs.
- Poll asynchronous Outbox side effects; do not assert email or handler results synchronously.
- Use `FakeEmailSender`, `FakeFeatureManager`, and `AdminTokenHelper` instead of real SMTP, environment flags, or Login setup flows.
- Architecture tests are part of the contract, not optional style checks. `OutboxCompletenessTests`, `InterceptorWiringTests`, audit safety tests, registration tests, naming tests, and Domain purity tests cover specific rules above.

### Architecture enforcement points

- Domain events and value objects are immutable records. Entities expose no public setters; aggregate methods own state transitions.
- Validators validate input shape only. Put uniqueness, ownership, and other business rules in the aggregate or handler.
- An endpoint delegates to one command/query handler. Direct DbContext access skips the decorator pipeline.
- A handler does not inject another handler. Use a Contracts event for write-side effects and an owner-provided shared interface for synchronous reads.
- `Shared/Contracts` contains immutable data records only: no business logic or module-private types.
- A handler rename is safe only with `[InboxHandlerKey]`; an event rename is safe only with `[EventTypeName]` before messages are queued.
- The Inbox is a deduplication optimization, not exactly-once delivery. Every event handler remains idempotent.
- `ICurrentUser` is per-request and therefore Scoped. Registering it Singleton can expose one request's identity to another.

### Pre-change questions

Answer these before coding:

| If the change... | Confirm... |
|---|---|
| Sends a side effect after a state change | It is a Contracts event persisted by the Outbox, not a direct module call or a post-save Hangfire enqueue. |
| Needs another module's data during the same request | The owner exposes a read-only port in `Shared/Application`; no module references another module assembly. |
| Adds persistence | The module owns the schema, configuration, resilient context registration, migration, and `IOutboxContext` registration. |
| Adds a secret-bearing input | Each credential-shaped top-level command property has `[property: SensitiveData]`; no nested secret hides from the non-recursive redactor. |
| Adds an auth endpoint | It preserves generic responses, timing behavior, trusted-proxy rate-limit partitioning, and the refresh IP fallback when no email exists. |
| Adds a list | Ordering, cursor predicate, projection, and `pageSize + 1` logic are stable before caching is considered. |

Do not turn an architecture-test failure into an exception. Read the linked guide, fix the dependency or ownership boundary, and retain the test as evidence.

### Security implementation guardrails

- Hash the raw refresh token with `RefreshToken.HashToken(...)` before lookup. Raw tokens are returned once and are never stored.
- Do not merge the revoked-token and expired-token branches. Reuse revokes the token family; natural expiry must not revoke other sessions.
- `LogoutCommand` carries the validated caller user ID, JWT `jti`, and expiry. Ownership mismatch for a refresh token is silent, while the caller's access-token `jti` is always revoked.
- Security headers are emitted after production forwarded headers and before response compression. CSP is report-only in Development; HSTS is never emitted there.
- An empty forwarded-header allowlist trusts all sources in ASP.NET Core. Production startup must reject missing `KnownProxies` and `KnownNetworks` configuration.
- The global rate limiter depends on trusted forwarded headers for meaningful client-IP partitioning. Preserve account partitioning for auth endpoints and IP fallback for refresh.
- The audit redactor does not recurse. Do not add nested credential values to commands or implement `ISkipAudit` until their safety model is intentionally redesigned.

## File storage

- Store files through `IFileStorage` (`Shared/Application/Ports`), bytes by opaque key only. Authorization, ownership, retention and business metadata belong to the owning module; build keys from identifiers you control, never from user-supplied file names.
- Modules never reference `Amazon.*`, `LocalFileStorage` or `S3CompatibleFileStorage`; the providers are internal to `Shared/Infrastructure` and `FileStorageBoundaryTests` enforces it. `Storage:Provider` selects `Local` or `S3Compatible`; when it is absent nothing is registered.
- A temporary URL is a bearer credential: authorize first, never log it. Storage credentials come from a secret store, never source control. See [file storage](docs/development/file-storage.md).

<!--#if (IncludePdf)-->
## Files and PDF

- Owners define/register `IPdfTemplate`, `IPdfModelProvider<TModel>` and `AddTemplateModel<TModel>()`; providers authorize and scope idempotent, read-only model lookup. Files never references owner assemblies.
- Requests carry references only, never models, HTML or PII. Persist `FileGenerationRequestedEvent` in the owner's Outbox with a stable idempotency key; the Files handler enqueues only the file id. Completion returns through the Files Outbox.
- Use `IFileAccess` for reads only after owner authorization. There is no public Files download endpoint; Local URL results are `null`, so stream through the owner.
- Modules never reference Gotenberg or the concrete renderer. Upload assets, never fetch URLs; keep Chromium network/JavaScript restrictions and the host's HTTP resilience opt-out unchanged.
- Change `FileRecord` state only through aggregate methods. Preserve xmin/lease claims and Ready-object reuse; there is no periodic recovery sweep: an execution that finds a live claim schedules one run for the lease expiry. Each generation attempt writes its own object key; a losing or failed attempt deletes its upload.
- Never log HTML, model values or exception text. Only whitelisted safe failure messages cross persistence/event/Hangfire boundaries. See [Files and PDF](docs/development/files-and-pdf.md).

<!--#endif-->
## Dependency and delivery rules

- Central Package Management is mandatory: versions belong only in `Directory.Packages.props`; `Directory.Build.props` contains build properties; normal project references have no `Version=`. See [dependency management](docs/development/dependency-management.md).
- Husky.Net installs hooks on `dotnet restore` outside CI. Commit messages use `type(scope)?: description`; scopes are lowercase alphanumeric plus `._-`.
- `commit-msg` validates the format; `pre-push` runs unit and architecture tests, not integration tests.
- Never commit secrets or key files. `scripts/check-secrets.sh` (`pre-commit`, `pre-push`, `secret-scan.yml`) blocks them and requires `gitleaks`; never bypass it with `--no-verify` or widen `.gitleaks.toml` for a real credential. See [security automation](docs/operations/security-automation.md#secret-and-sensitive-file-check).
- Branch-push workflows that run GitVersion (`ci-develop.yml`, `ci-staging.yml`, `ci-main.yml`) must use `actions/checkout@v4` with `fetch-depth: 0`. Removing it silently produces incorrect versions.

See [API and platform operations](docs/api-and-platform-operations.md) for release, coverage, Docker, Aspire, and smoke-test contracts.
