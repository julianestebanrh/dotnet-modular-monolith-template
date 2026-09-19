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
- Cleanup removes Outbox rows only; Inbox cleanup is not automated. Add a dedicated job if growth requires it.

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
