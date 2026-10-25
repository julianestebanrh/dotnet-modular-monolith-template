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
- Retrying execution strategies cannot be combined directly with a manual `Database.BeginTransactionAsync()`. The current code uses one `SaveChangesAsync` implicit transaction per write. A future multi-save transaction must execute through `context.Database.CreateExecutionStrategy().ExecuteAsync(...)`.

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
- `OutboxMessage.Error` holds exception types, the number of failed handlers and the attempt (for example `1 of 2 handlers failed: InvalidOperationException (attempt 1/3)`); full exception details are in the logs.
- Dispatch fans out to all handlers of an event, each in its own DI scope, with `RetryCount` increasing once per pass and Inbox rows deciding which handlers still need to run. See [module communication](../architecture/module-communication.md).
- Cleanup removes Outbox rows only; Inbox cleanup is not automated. Add a dedicated job if growth requires it.

## Sequences that include UserManager

`UserManager` methods such as `CreateAsync` and `AddToRoleAsync` call `SaveChanges` themselves, so a handler that also writes Outbox rows or other entities would otherwise commit in several steps and can leave a half-finished result after a failure. Run such a sequence inside one explicit transaction through the execution strategy (`Database.CreateExecutionStrategy().ExecuteAsync(...)` with `BeginTransactionAsync`, because `EnableRetryOnFailure()` forbids a bare transaction), create the entities inside the delegate, clear the change tracker at its start, and commit last. `RegisterCommandHandler` is the reference (`LoginCommandHandler` applies it to the counter reset and refresh token), and `RegisterAtomicityTests` and `LoginAtomicityTests` show how to prove it with a database trigger that fails the last write.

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

`MigrateAsync()` runs before the API serves requests; a failing migration crashes startup. The integration fixture also migrates its container database.

Production schema history is forward-only. Once a migration has reached any environment, treat it as immutable. Correct an error with a new compensating migration, never an edited or relied-upon down migration.

Before staging or production:

```bash
dotnet ef migrations script <from> <to> --project src/Modules/Identity --startup-project src/Api --context IdentityModuleDbContext
```

1. Review the generated SQL as a team.
2. Confirm its schema impact matches the stated intent.
3. If it is wrong after merge, ship a new forward migration.
