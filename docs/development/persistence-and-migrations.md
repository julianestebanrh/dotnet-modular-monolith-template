# Persistence and Migrations

Read this before changing an entity, DbContext, mapping, query, or migration. Module-boundary rules and the Outbox contract are in [`../../AGENTS.md`](../../AGENTS.md); interaction examples are in [module communication](../architecture/module-communication.md).

## EF Core rules

- Each module owns one DbContext, one PostgreSQL schema, and its own migration history. Never join schemas through EF.
- Each entity has exactly one `IEntityTypeConfiguration<T>` in Infrastructure. Use Fluent API, never Domain data annotations.
- Entities created through factories need a private parameterless constructor for EF materialization.
- `IdentityModuleDbContext.OnModelCreating` must call `base.OnModelCreating(modelBuilder)` first; otherwise ASP.NET Identity tables are not configured.
- Do not enable lazy loading. Use explicit `Include` or a DTO projection.
- Read-only query handlers use `AsNoTracking()`.
- Persist enums as strings: `builder.Property(x => x.Status).HasConversion<string>();`.
- `IAuditable.CreatedAt` and `UpdatedAt` remain `default(DateTime)` until `SaveChangesAsync`; `BaseModuleDbContext.OnBeforeSaveChanges` assigns them. Assert timestamps after saving.

## Named filters and isolation

EF 10 named filters support surgical bypasses:

```csharp
entity.HasQueryFilter("UserIsolation", i => i.UserId == _currentUser.UserId);
entity.HasQueryFilter("SoftDelete", i => i.DeletedAt == null);

var items = await dbContext.Items
    .IgnoreQueryFilters(["UserIsolation"])
    .ToListAsync(ct);
```

`IgnoreQueryFilters()` without names disables **all** filters. Use the named overload to preserve unrelated protection. Named filters require EF 10; earlier EF versions only allow one global filter that cannot be independently bypassed.

## DbContext registration and resilience

- Register the domain-event interceptor through DI and add it with `DbContextOptionsBuilder.AddInterceptors(...)`, never in `OnConfiguring`. It is Singleton and must be resolved from DI so its dependencies work. `InterceptorWiringTests` validates each module.
- Each module's `UseNpgsql(...)` must call `EnableRetryOnFailure()` for transient database errors.
- Retrying execution strategies cannot be combined directly with a manual `Database.BeginTransactionAsync()`. Multi-save transactions must execute through `context.Database.CreateExecutionStrategy().ExecuteAsync(...)`; the Identity sequences below and opt-in owner idempotency use this pattern.

```csharp
options.UseNpgsql(
           configuration.GetConnectionString("appdb"),
           npgsql => npgsql.EnableRetryOnFailure())
       .UseSnakeCaseNamingConvention();
```

## Outbox and Inbox persistence

Every participating context implements and is registered as `IOutboxContext`; see the contract for the required registration. The interceptor serializes domain events to an Outbox row in the same transaction.

`ProcessOutboxMessagesJob` is at-least-once. Before dispatch, it calls `IInboxService.IsProcessedAsync(messageId, handlerKey)`; after success it calls `MarkProcessedAsync(...)`. `shared.inbox_messages` has composite primary key `(message_id, handler_type)`, and `MarkProcessedAsync` uses `ON CONFLICT DO NOTHING` for concurrent instances.

- `IInboxService` is Scoped and backed by `SharedAuditDbContext`.
- Stable `[InboxHandlerKey]` values avoid a handler rename replaying old messages. The fallback is the handler `FullName`.
- A crash after handling but before the inbox insert commits still permits one redelivery; handlers must be idempotent.
- Credential fields of Contracts events carry `[property: OutboxEncrypted]`. The interceptor (`ConvertDomainEventsToOutboxMessagesInterceptor`) rewrites them as `enc:v1:<ciphertext>` for every Added `OutboxMessage`, including rows created with `OutboxMessage.Create(...)`; the JSON envelope stays valid and the `jsonb` column is unchanged. `ProcessOutboxMessagesJob` decrypts before deserializing, and replaces the fields with `[redacted]` once a message is processed, inbox-skipped or dead-lettered (never while it will still be retried). Values without the `enc:v1:` prefix are read as-is, so messages queued before the change keep working. `Outbox:EncryptSensitiveFields=false` disables only the write-time encryption.
- The same interceptor stamps every Added `OutboxMessage` with the current W3C `traceparent` (`TraceParent`, `trace_parent`), so delivery continues the producing trace; see [Outbox observability](../operations/outbox-observability.md#traces).
- `OutboxMessage.Error` holds exception types, the number of failed handlers and the attempt (for example `1 of 2 handlers failed: InvalidOperationException (attempt 1/10)`); full exception details are in the logs.
- Dispatch fans out to all handlers of an event, each in its own DI scope, with `RetryCount` increasing once per pass and Inbox rows deciding which handlers still need to run. See [module communication](../architecture/module-communication.md).
- Failed attempts back off exponentially: the next attempt time is written to `locked_until_utc`, so the claim query skips the row until it is due. `Outbox` options (validated at startup): `MaxRetries` (10), `RetryBaseDelaySeconds` (10, doubling), `RetryMaxDelaySeconds` (900), `BatchSize` (20), `DeadLetterRetentionDays` (30). A message that exhausts its retries, has an unknown type or an empty payload gets `dead_lettered_on_utc` as well as `processed_on_utc`; operators replay it through `IOutboxDeadLetterService` (Administration endpoints, see the [runbook](../operations/runbooks.md#stuck-or-failed-hangfire-or-outbox-processing)).
- Weekly cleanup deletes delivered Outbox rows older than seven days, dead letters older than `Outbox:DeadLetterRetentionDays`, and Inbox markers older than 30 days (`CleanupOutboxMessagesJob`, `CleanupInboxMessagesJob`). Pending Outbox rows have no TTL. These are eligibility cutoffs, not an adopter retention policy; see the [data inventory](../operations/scaling-and-recovery.md#stored-data-inventory-and-retention).

## Sequences that include UserManager

`UserManager` methods such as `CreateAsync` and `AddToRoleAsync` call `SaveChanges` themselves, so a handler that also writes Outbox rows or other entities would otherwise commit in several steps and can leave a half-finished result after a failure. Run such a sequence inside one explicit transaction through the execution strategy (`Database.CreateExecutionStrategy().ExecuteAsync(...)` with `BeginTransactionAsync`, because `EnableRetryOnFailure()` forbids a bare transaction), create the entities inside the delegate, clear the change tracker at its start, and commit last. `RegisterCommandHandler` is the reference (`LoginCommandHandler` applies it to the counter reset and refresh token), and `RegisterAtomicityTests` and `LoginAtomicityTests` show how to prove it with a database trigger that fails the last write.

## Owner idempotency ledgers

Owner idempotency is opt-in per operation. `PostgresIdempotency` is a small transaction helper over the **supplied owner DbContext**, not another shared database context or command pipeline. The owner maps `IdempotencyEntry` with Fluent API in its schema and applies its caller-isolation filter. Example's new `AddOwnerIdempotency` migration creates only `example.idempotency_entries`; existing migrations remain unchanged.

| Stored field | Purpose |
|---|---|
| `user_id`, `operation`, `key` | Composite primary key; isolates callers and stable versioned operations. GUID keys are normalized before locking and lookup. |
| `fingerprint` | SHA-256 of business-relevant semantic input; detects conflicting reuse without storing the raw request. Do not treat a digest as safe storage for low-entropy secrets. |
| `status_code`, `body`, `content_type`, `location` | Explicitly approved, non-sensitive success representation. Body is `text`, not `jsonb`, to preserve its exact serialized form. |
| `created_at` | Operational timestamp from `TimeProvider`, useful when defining an adopter-owned retention policy. |

The helper opens a Read Committed transaction **inside** `CreateExecutionStrategy().ExecuteAsync(...)`. A PostgreSQL transaction-scoped advisory lock hashes owner schema/caller/operation/key; a collision only serializes unrelated work, because the complete primary key still determines identity. The winner saves business state and Outbox, saves the response ledger last, then commits. Any last-write failure rolls all three back. Retries recreate aggregates inside the delegate after clearing the tracker; a committed ledger survives response loss and resolves an uncertain commit without creating another item or business event.

Only operation-owned database writes belong in the delegate. No external API, email or post-save job enqueue may run there. Normal aggregate `SaveChangesAsync` still sets audit timestamps and enforces `UserIsolation`. Request audit decorators may log each request/retry separately; that operational audit is not the business operation's atomic ledger.

**Retention is an adopter decision, not a built-in TTL.** This implementation does not automatically delete keys. Define a replay horizon, maximum response size, expected ledger growth and an approved cleanup process before deployment. Deleting a ledger record permits that key to execute again, even if the original business row remains. Do not silently reuse the legacy cache's 30-minute TTL for business guarantees. Coordinate backups/restores of the ledger, business data and Outbox; partial restoration can destroy their consistency.

Generate/review owner migration SQL before rollout, deploy the schema before enabling participating writers, and keep the stored response/operation contract compatible across versions and rolling deployments. Changing the operation identifier intentionally creates a new key scope; it is not a harmless rename. See [the HTTP contract and adoption checklist](application-patterns.md#http-idempotency-opt-in-at-the-owner).

## Data Protection key ring

`SharedAuditDbContext` implements `IDataProtectionKeyContext`; keys are stored in `shared.data_protection_keys` (migration `AddDataProtectionKeys`) under the fixed application name `ModularMonolith`, so every instance and restart reads the same ring. It protects Identity confirmation/reset tokens and the Outbox credential fields (purpose `ModularMonolith.Outbox.EventFields.v1`).

- Production: set `DataProtection:KeyProtection:CertificatePath` (PKCS#12) and `CertificatePassword` from a secret store so keys are encrypted at rest. Without a certificate, Production logs a startup warning. All instances need the same database, application name and certificate private key; keep old certificates.
- Losing the key ring or the certificate makes existing tokens and unprocessed encrypted Outbox rows unreadable. Tokens are short-lived, but see the runbook before restoring or rotating.
- Rollout order when enabling `Outbox:EncryptSensitiveFields` on an existing system: deploy readers (this version) everywhere first, then keep the flag on. An older instance cannot decrypt `enc:v1:` rows and would email a ciphertext token.

## Migrations: module-owned and forward-only

Migration histories live in each module, for example:

- Identity: `src/Modules/Identity/Infrastructure/Persistence/Migrations/`
- Example: `src/Modules/Example/Infrastructure/Persistence/Migrations/`

```bash
dotnet ef migrations add <Name> --project src/Modules/Identity --startup-project src/Api --context IdentityModuleDbContext
```

`MigrateAsync()` runs before the API serves requests **in every instance**; a failing migration crashes startup and long DDL/lock waits hold new-instance readiness. A dedicated connection now holds one session advisory lock across **all** context migrations and Identity seeding, before EF computes pending migrations. `StartupMigrations:LockTimeoutSeconds` bounds acquisition (default 300, required positive); expiry aborts startup. Success and failure release the lock. The fresh-database concurrency regression covers the duplicate-DDL race that EF/Npgsql per-transaction history locks alone did not prevent. The integration fixture also migrates its container database. Authoring/forward-only rules are unchanged: serialization does not make startup an all-module transaction. Use a direct/session-stable startup connection (not PgBouncer transaction pooling); serialize old unprotected binaries during the first rollout, keep advisory keys distinct from other apps, and separately coordinate contexts split across databases. See the [rollout contract and evidence limits](../operations/scaling-and-recovery.md#migration-rollout-contract).

Production schema history is forward-only. Once a migration has reached any environment, treat it as immutable. Correct an error with a new compensating migration, never an edited or relied-upon down migration.

Before staging or production:

```bash
dotnet ef migrations script <from> <to> --project src/Modules/Identity --startup-project src/Api --context IdentityModuleDbContext
```

1. Review the generated SQL as a team.
2. Confirm its schema impact matches the stated intent.
3. If it is wrong after merge, ship a new forward migration.

### Authoring for rolling deployments

Old and new binaries/jobs may coexist. Expand first with additive schema that old readers and writers tolerate; backfill separately with an approved resource budget and validation. Never remove or rename a column in the same release that stops using it. Only contract in a later reviewed forward migration after old readers/writers/jobs are gone, data is verified and the application rollback window has closed. Review constraints/defaults, stored event/job signatures and ledger response compatibility as well as columns.

Each migration is normally transactional on PostgreSQL, but earlier committed migrations/contexts remain after a later failure; startup is not an all-module transaction. Transaction-suppressed SQL can leave partial effects. Inspect actual schema/history and use a compensating forward migration, never edit deployed history to force retry. The operator procedure and separate pre-deploy migration-job adoption requirements are in [scaling and recovery](../operations/scaling-and-recovery.md#migration-rollout-contract). Preserve the [Identity revocation transition warning](identity-and-security.md#postgresql-access-token-revocation) when planning mixed-version rollout.
