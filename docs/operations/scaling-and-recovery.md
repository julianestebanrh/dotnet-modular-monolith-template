# Scaling, migration rollout and recovery

**Startup serializes migrations and seeding with a database session lock; scaling still requires shared durable storage and a rehearsed recovery plan.** The template supplies coordination mechanisms, not a certified fleet size, retention policy or recovery objective. Complete the adoption record below before production; no deletion jobs, production-data changes or deployment automation are introduced by this guide.

## Evidence and boundaries

| Evidence | What it establishes | What it does not establish |
|---|---|---|
| `tests/IntegrationTests/Production/MigrationRaceTests.cs`, `RecoveryRehearsalTests.cs` | Two concurrent API startups on a fresh database migrate, become ready, have no pending module migrations and preserve one complete, nonduplicated role/permission set. A held startup lock times out without migrating; non-positive timeouts fail before migration; success and injected migration failure release the session lock. The existing initialized-database startup and full PostgreSQL dump/restore rehearsal remain covered, including restored user, revocation, archived Outbox sentinel, key identifiers, login and unprotect. | Not production-scale timing, mixed old/new binaries, transaction-pooling proxies or split-database coordination. The original unprotected empty-database race produced `42P07: relation "inbox_messages" already exists`; it is now a retained RED/GREEN regression. |
| Existing `Shared/OutboxHardeningTests.cs`, `Shared/OutboxMultiConsumerTests.cs`, `Shared/OutboxShutdownTests.cs`, `Infrastructure/DataProtectionKeyRingTests.cs`, `Identity/IdentitySeederConcurrencyTests.cs`, `Production/RedisOutageAuthenticationTests.cs` under integration tests | Regression coverage for Outbox claims/redelivery, consumers, shutdown, independent key providers, role-claim concurrency and cache-independent authentication. | No production load/failover certification, exactly-once external delivery or arbitrary fleet-size guarantee. |
| Source references below | Configuration, storage ownership and cleanup behavior inspected in this version. | Statements labelled source-only are not end-to-end operational rehearsals. Adopter policies and external-provider guarantees remain unverified. |

### Reproduce the isolated rehearsal

With Docker running and the existing dependencies restored:

```bash
orbctl start
CI=true dotnet test tests/IntegrationTests --filter 'FullyQualifiedName~RecoveryRehearsalTests|FullyQualifiedName~MigrationRaceTests' --no-restore --nologo
```

The tests use the existing `Integration` collection's **new Testcontainers `postgres:17-alpine`**, never an operator connection. The fixture generates fresh database names (`rehearsal_<random id>`: startup, timeout/failure, dump source and restore target) per run and rejects names/connections it did not create. Only synthetic users/passwords/payloads are used. No secret, token or connection string is printed by the helper. Stopping the source API before the dump bounds worker writes; external SMTP is faked. Re-running creates fresh infrastructure. Omit this filter/these tests when Docker is unavailable; report the proof unavailable, not passed.

Inside that container, Testcontainers `ExecAsync` executes the equivalent of these argv commands (not a host shell script):

```text
pg_dump -U <fixture username> -d <generated source database> -Fc -f /tmp/<generated source database>.dump
pg_restore -U <fixture username> -d <generated NEW target database> --exit-on-error /tmp/<generated source database>.dump
```

Both exit codes must be zero. Database schemas come from the real API startup migrations and Hangfire initialization, not a hand-written schema. The archive never leaves the container; databases/archive disappear with Testcontainers teardown. No cleanup command targets an existing database. The restore target is empty; there is no `--clean` or destructive overwrite.

**Unverified by this rehearsal:** production-size timing/RPO/RTO, point-in-time/WAL recovery, separate-cluster ownership/grants/extensions, a protecting certificate (the test uses the Development key ring), object-store snapshots, live pending Outbox replay, external email/PDF side effects, backup encryption/off-site access, and cross-version rollout. The dump includes all database schemas/Hangfire, but sentinel assertions are limited to the rows/keys listed above; it does not assert every table's contents or execute restored Hangfire jobs. PostgreSQL role/global-object backups are a separate adopter responsibility.

## Scaling contract

The following is source-backed; adopt and measure it before adding replicas.

| Component | Shared safety / instance-local state | Adopter action and evidence path |
|---|---|---|
| Outbox claims | One `UPDATE … FOR UPDATE SKIP LOCKED … RETURNING` claims up to 20 rows per context and writes a five-minute lease. Normal completion releases it; a crash waits for expiry. FIFO is within each claimed batch, **not global ordering across workers**. Leases are not renewed: a pass longer than five minutes can overlap a new claim. Inbox cannot remove the crash window or make external effects exactly once. | Keep consumers idempotent; measure complete batch latency against lease expiry and downstream capacity. `src/Shared/Infrastructure/Outbox/ProcessOutboxMessagesJob.cs`; [shutdown runbook](runbooks.md#normal-shutdown-and-abrupt-termination). |
| Hangfire | Each host registers the same recurring IDs via `RecurringJob.AddOrUpdate` once at `ApplicationStarted`. Shared PostgreSQL Hangfire storage coordinates recurring definitions/scheduling across servers; registration is an update, not one definition per replica. That is not a guarantee of single execution after crashes/retries. | All replicas must use the same Hangfire database/schema, compatible serializers/job signatures and recurring definitions. Avoid mixed-version scheduling changes. Registration/storage wiring: `src/Api/Program.cs`, `src/Shared/Infrastructure/Extensions/OutboxServiceExtensions.cs`, `src/Modules/Identity/IdentityModule.cs`; installed Hangfire 1.8.24/PostgreSql 1.21.1. Fleet deduplication under failover is **not separately rehearsed here**. |
| Data Protection | PostgreSQL `shared.data_protection_keys`, fixed application name `ModularMonolith`; independent instances can read the same ring. | Share DB, application name and protecting certificate/private key; retain old certificates. `src/Shared/Infrastructure/Extensions/DataProtectionKeyRingExtensions.cs`; [key-ring contract](../development/persistence-and-migrations.md#data-protection-key-ring). |
| Rate limits | Fixed-window counters and IP/account/user partitions are **in memory per process**. A partition reaching all N healthy instances can obtain roughly N times a configured per-instance budget (window alignment/boundary bursts matter); a restart loses counters. Stickiness does not create a fleet-wide security boundary. | Decide a fleet/edge abuse budget, trusted forwarding and distributed/edge enforcement; load-test both global and endpoint policies (AND semantics). `src/Api/Extensions/RateLimitingExtensions.cs`. |
| Query cache | Keyed best-effort Redis cache shared by replicas; no authoritative business/security state. Miss/outage runs the handler; invalidation failures may leave entries until TTL. The unkeyed `ICacheService` is strict, not this fallback contract. | Ensure cache keys isolate callers, bound staleness, and size PostgreSQL for a cold cache/outage. `src/Shared/Infrastructure/Extensions/CacheServiceExtensions.cs`; [Redis runbook](runbooks.md#redis-degradation). |
| Cache breaker | Singleton `BestEffortCacheService` has a 500 ms operation deadline and **process-local** 30-second breaker. Each replica opens/probes independently; late writes may finish. | Account for fleet-wide fallback/probe traffic and missed invalidations; no distributed breaker is promised. `src/Shared/Infrastructure/Caching/BestEffortCacheService.cs`. |
| Local/S3 storage | Local resolves paths under the process's configured root: another instance cannot read them unless it mounts the same shared volume. S3-compatible instances can use the same bucket/prefix; provider-level availability/consistency is external. | Use a shared durable volume with appropriate filesystem semantics or S3-compatible storage; coordinate provider, prefix and permissions. `src/Shared/Infrastructure/Storage/LocalFileStorage.cs`, `S3CompatibleFileStorage.cs`. Neither provider is a backup strategy. |
| Metrics | Gauges are per-instance snapshots of shared tables; counters are per-process and reset at restart. | Aggregate gauges with **max per context**, counters with sum of rate/increase, not raw cumulative values. Track exporter instance identities and staleness during rollouts; [Outbox observability](outbox-observability.md) owns alert candidates. |
| Request identity/state | Scoped `CurrentUserService` reads the current `IHttpContextAccessor`; middleware `HttpContext.Items`/response capture live only for that request. They are not shared sessions or background identity. | Pass explicit authorized references to durable work; never capture HttpContext/scoped identity in a singleton or background job. `src/Modules/Identity/Infrastructure/Auth/CurrentUserService.cs`, `IdentityModule.cs`, `src/Api/Middleware/AuthAccountRateLimitKeyMiddleware.cs`. No affinity is required for this request state. |
| Legacy Idempotency-Key | Redis can replay a response written by a different instance for 30 minutes. Concurrent misses, cache loss/expiry, or breaker bypass can execute again; it is **best-effort**, not a distributed write lock. | Use the owner ledger for participating transactional writes; neither path guarantees exactly-once external effects. `src/Api/Middleware/IdempotencyKeyMiddleware.cs`; [owner idempotency](../development/application-patterns.md#http-idempotency-opt-in-at-the-owner). |

### Fleet and capacity questions (no template fleet limit)

Measure normal, cold-cache, migration and failover conditions. Record the tested fleet size, workload mix and headroom, not a guessed maximum:

- What are request rates, authenticated fraction, latency objectives, query plans, database CPU/IO/WAL, connection-pool sizes **per process**, total API/Hangfire connections, and provider connection limits?
- Can PostgreSQL handle cache-miss traffic plus audit writes and **one indexed revocation existence lookup per otherwise valid authenticated request with a JTI**? `TokenRevocationService.IsRevokedAsync` uses `AsNoTracking().AnyAsync` on the primary key; signature/lifetime validation precedes it in `IdentityModule.cs`.
- Each scheduled Outbox execution (nominally every **10 seconds**, not a deadline) visits each registered context, issues a claim and, after saving, **one backlog aggregate query per context/pass**, even for empty work. What is the cost at the observed backlog, worker concurrency and pass duration? Inbox checks/marks and handler writes add work. More API replicas do not imply a simple N-fold recurring schedule.
- How quickly do batches drain versus incoming events, and can a complete batch/consumer path exceed the five-minute lease? What SMTP/PDF/object-store concurrency and rate limits apply?
- What peak object sizes, generations/retries, audit/request sizes, refresh rotations and ledger response sizes drive storage/WAL/backup growth? Measure bytes/index bloat and restore time, not just row counts.
- At the chosen N, do edge limits, process restarts, dependency outages and shutdown/drain meet the adopter's abuse/delivery objectives? Rehearse before increasing N.

## Migration rollout contract

### What the template does today

`src/Api/Extensions/MigrationExtensions.cs` calls `MigrateAsync` in **every instance**, before `RunAsync`: Shared → Identity → Certificates (if enabled) → Files (if enabled) → Example (if enabled), then `IdentitySeeder.SeedAsync`. Administration and Notifications own no DbContext/schema. Hangfire initializes its own schema separately (`src/Api/Program.cs`). A failing migration aborts startup; a long migration or lock wait prevents that new process from serving readiness/traffic. Existing instances may also be blocked by DDL locks.

A **session-level PostgreSQL advisory lock** now surrounds the entire sequence, including `IdentitySeeder.SeedAsync`. `StartupMigrationLock` opens a dedicated, non-pooled/non-multiplexed connection using the configured Shared context's `appdb` connection string (including Aspire configuration). It retries `pg_try_advisory_lock` every 100 ms with an overall `StartupMigrations:LockTimeoutSeconds` deadline (default **300 seconds**, required positive). A timeout throws a clear `InvalidOperationException` and aborts startup, rather than waiting forever. Information logs announce waiting and acquisition after waiting; they never include connection strings. The lock is explicitly unlocked in async-disposal cleanup, including when a migration/seeding call throws; the connection is always disposed. PostgreSQL releases session locks when the session ends, including after detecting a crashed client.

The fixed bigint key is `0x4D4D537461727475` (ASCII `MMStartu`, big-endian). Keep it stable across releases; adopters sharing a database with another application using advisory locks must keep their keys distinct. This is whole-startup **serialization, not an all-module transaction**. Installed EF Core/Relational **10.0.10** / Npgsql provider **10.0.3** history-table locks alone were insufficient: Npgsql locks per migration transaction while EF computes pending migrations once, permitting duplicate DDL with two or more pending migrations. The session lock is acquired before EF computes any pending list and retained through all contexts and seeding.

**Limits:** use a direct PostgreSQL or session-pooling connection for startup; PgBouncer **transaction-pooling mode is unsupported** because advisory locks need a session-stable connection. Old binaries without this lock can still race during the **first rollout**: serialize/drain their migrator starts until all participants use the lock. The lock coordinates only its database; deployments splitting contexts across different databases need adopter-owned coordination. Hangfire schema initialization is separate. Development-only admin seeding remains unsuitable for production provisioning; verify role/permission completeness rather than trusting a seed log.

### Safe release sequence

1. Take/verify a recoverable coordinated backup, establish compatibility with the currently running version, review generated SQL and rehearse on representative **isolated** infrastructure. Reserve an adopter-owned DDL lock/startup budget and observation window.
2. **Expand first:** additive tables/nullable columns/indexes compatible with old readers/writers; stage data backfills separately, with validated progress and resource budgets. Never remove/rename a column in the same release that stops using it. Avoid new mandatory constraints/default semantics old writers cannot meet.
3. Let the startup session lock serialize new instances' migrations and seeding. Verify the direct/session-stable connection and positive timeout cover the expected migration duration plus preceding holders' work; this deadline bounds lock acquisition, not the migrations themselves. On the first rollout, serialize/drain starts of old binaries without the lock. If a change blocks old traffic or the two versions are incompatible, use an approved drain/maintenance window, not a nominal rolling deploy. Validate migration history, role permissions and readiness before promotion.
4. Roll compatible application instances gradually, monitor latency/errors/Outbox and respect [termination budgets](../api-and-platform-operations.md#termination-budget-finish-one-outbox-message-not-the-batch). Backfill/dual-read or dual-write transitions belong to the owning module. Keep old binaries compatible with the expanded schema for the approved application rollback window.
5. **Contract later:** after all old readers/writers/jobs are gone, backfill is verified and the rollback window is closed, a separately reviewed forward migration may remove obsolete schema. Preserve event/job/ledger compatibility too.

For the additive `AddRevokedAccessTokens` Identity migration, old instances neither write nor check the new table. Follow the existing [revocation transition/backfill warning](../development/identity-and-security.md#postgresql-access-token-revocation); an additive table alone does not make mixed validators safe.

A separate pre-deploy migration job can centralize DDL permissions and isolate long migration time from API readiness. **This template does not supply or select one.** An adopter moving to it must build a reviewed runner/bundle for every enabled context in the same order, handle seeding explicitly, remove/gate API startup migration calls, separate migration/runtime credentials (including Hangfire schema initialization), enforce a single deployment authority and verify histories before rolling API binaries. A job must participate in the same startup advisory-lock protocol or be the sole migrator; leaving an uncoordinated job alongside API migrators reintroduces the race. No code/workflow for that move is added here.

### Failure partway through

EF normally wraps each migration in a transaction; PostgreSQL supports transactional DDL. On an ordinary migration failure, its uncommitted work/history entry rolls back; **previously committed migrations and contexts remain applied**. There is no all-module startup transaction. Transaction-suppressed statements (for example a deliberately nontransactional index operation), external work or manual SQL can leave partial effects: inspect the generated SQL and database before retrying. No injected mid-migration failure test is provided here; these are source/API-documented transaction semantics, not a rehearsal of every failure mode. See [EF migration transactions](https://learn.microsoft.com/ef/core/managing-schemas/migrations/managing#arbitrary-changes-via-raw-sql).

Stop promotion, preserve error type/history/lock evidence without credentials, identify actual schema effects with the database owner, and ship a reviewed compensating **forward** migration when needed. Do not edit shipped history, delete tables/history to force a retry, or assume binary rollback repairs schema. Use [Failed migration at startup](runbooks.md#failed-migration-at-startup).

## Stored-data inventory and retention

This table is **source-only inventory**, not a deletion policy or a retention SLA. Cleanup thresholds are eligibility cutoffs, not exact maximum ages: scheduled jobs must actually run. Legal holds/deletion, encryption, archive access and backup retention are adopter-owned. No new cleanup is authorized by a gap below.

| Dataset / owning schema | Purpose and writer | Growth driver | Built-in cleanup, verified in code | Adopter decision |
|---|---|---|---|---|
| Identity `AspNetUsers`, `AspNetRoles`, user/role claims, logins, user roles, user tokens (`AspNet*` tables in Initial migration) | Accounts/authorization; Identity UserManager/RoleManager and handlers | Users, roles, claims, identity flows | **No age-based retention.** Account deletion anonymizes user PII and revokes refresh tokens; it is not whole-system data erasure. | Account lifecycle, legal deletion across modules/audit/backups, provisioning and role review. |
| `identity.refresh_tokens` | Hashed refresh sessions; login/refresh/logout/reset handlers | Login and every rotation; retained expired/revoked rows | **No scheduled cleanup** for expired/revoked tokens. FK cascade exists for physical user deletion; anonymization leaves rows. | Session-history horizon, reuse-detection/security implications, approved archival/deletion. |
| `identity.revoked_access_tokens` | JWT denylist; logout in same Identity save | Revoked access tokens | Daily `CleanupRevokedAccessTokensJob`: delete only `ExpiresAtUtc < now - 1 hour`. | Job monitoring and backup consistency; never purge live revocations. |
| `shared.audit_logs` | Redacted command/outcome audit; `AuditLogService` | Audited requests/retries and serialized input size | **None.** | Compliance retention/legal holds, archive and deletion approval. |
| `shared.data_protection_keys` | Token/Outbox cryptographic ring; Data Protection EF repository | Key generation/rotation | **No template pruning.** Expiration is not safe deletion. | Retain keys and old protecting certificates as long as protected data/backups require them. |
| `identity.outbox_messages`; optional `example`, `certificates`, `files` `.outbox_messages` | Transactional event delivery; owner saves/interceptor/Enqueue; processor updates | Business events, payload size and backlog | Weekly `CleanupOutboxMessagesJob`: processed (including dead-lettered) rows whose `ProcessedOnUtc < now - 7 days`. **Pending rows have no TTL.** | Delivery/dead-letter alerting, replay investigation horizon and encrypted-data lifecycle. |
| `shared.inbox_messages` | Per-message/handler deduplication; `InboxService` | Successful message-handler pairs | Weekly `CleanupInboxMessagesJob`: `ProcessedAtUtc < now - 30 days`. | Replays/restores older than this horizon may re-run consumers; investigate unresolved old Outbox work before relying on deduplication. |
| `hangfire` tables (job, state, arguments/parameters, queues, server/heartbeat, recurring definitions, sets/counters/locks and schema metadata) | Scheduler/execution state; Hangfire PostgreSql/server/client | Jobs, state transitions, failures, retries and servers | **No template-defined blanket retention.** Hangfire has its own expiry of finished jobs; failed/retained state must not be assumed bounded by it. | Verify installed provider expiration behavior, failed-job history/arguments sensitivity, recurring backlog and approved retention. No fixed history TTL is certified here. |
<!--#if (ExampleModule)-->
| Optional `example.items` | Sample user-owned business rows; Example handlers | Creates/updates and soft deletions | **No age-based purge**; soft deletion keeps data. | Business lifecycle, archival/legal deletion and cache invalidation. |
| Optional `example.idempotency_entries` | Atomic operation/approved-response ledger; `PostgresIdempotency` over owner context | Unique caller/operation/key and stored response size | **None**, intentionally no TTL. | Replay horizon and maximum response size; deletion permits key re-execution. Restore with owner rows/Outbox. |
<!--#endif-->
<!--#if (SampleEnabled)-->
| Optional `certificates.certificates` | Owner requests and file completion references; Certificates handlers | Requested documents and state | **None.** | Owner data retention/deletion, document consistency and legal holds. |
<!--#endif-->
<!--#if (IncludePdf)-->
| Optional `files.file_records` | Generation state/object references; Files handlers/jobs | Unique generation requests and attempts | **No record/Ready-file TTL.** | Metadata/object lifecycle together, orphan review, owner privacy/retention policy. |
| Local objects or S3-compatible bucket/prefix | Stored bytes; `IFileStorage` callers / `GenerateFileJob` | File count, object size, attempts/provider versions | **No lifecycle purge.** Generation deletes losing/failed attempt uploads where possible; this is not general retention. | Durable shared storage, versioning/backup, object/metadata consistency, orphan and legal-deletion procedures. |
<!--#endif-->
| EF `__EFMigrationsHistory` and Hangfire schema version metadata | Applied schema versions; migrators | Deployed migrations | **None; do not prune to force migrations.** | Include histories and provider metadata in recovery. |
| Redis query and legacy replay entries (not a business ledger) | Cache decorators/middleware | Key cardinality, cache durations and replay responses | Query TTL from `CacheDuration`; legacy replay TTL 30 minutes, plus provider eviction/loss. | Disposable capacity/eviction/security and tolerated staleness; no backup dependency. |

Inventory sources: `src/Modules/*/Infrastructure/Persistence/` contexts/configurations/migrations; `src/Shared/Infrastructure/Auditing/`, `Inbox/`, `Outbox/`; `src/Modules/Identity/Infrastructure/Jobs/CleanupRevokedAccessTokensJob.cs`; `src/Modules/Identity/Features/DeleteAccount/DeleteAccountCommandHandler.cs`; `src/Modules/Files/Jobs/GenerateFileJob.cs`; `src/Shared/Infrastructure/Idempotency/PostgresIdempotency.cs`; `src/Api/Program.cs` (Hangfire); `src/Api/Middleware/IdempotencyKeyMiddleware.cs`. Notifications/Administration have no private stored dataset: their writes use the listed shared/owner infrastructure. Backup archives, operational logs/traces and secret-store history also need adopter policies, but their storage is outside the application's schemas.

## Recovery contract

### Restore set and security consequences

- Restore **all enabled module schemas + shared + EF histories + Hangfire from the same database point in time**. The template normally keeps them in one `appdb`; if an adoption splits connections/databases, it must supply a consistent cross-database recovery method. Restoring only business rows, a ledger, Outbox or Inbox can lose atomicity/deduplication. Stop/drain API writers and workers under an approved procedure before recovery/promotion; do not allow restored Hangfire work to contact real downstream systems until replay is authorized.
- Retain `shared.data_protection_keys` **and the matching protecting certificate/private key/password**, fixed application name and old certificates. Restore compatible runtime configuration/secrets through the approved secret store, not a database dump or ticket. JWT secret/issuer/audience/lifetimes, storage credentials/provider/prefix, mail settings and deployment artifacts must be accounted for.
<!--#if (IncludePdf)-->
- Restore object storage/Local volume consistent with `files.file_records` (including object versions/keys) and owner references. A database dump does not capture bytes. Missing Ready objects do not automatically regenerate on a read. Validate authorized downloads and pending generation before resuming workers.
<!--#endif-->
- **Redis is rebuildable/disposable.** Flush/rebuild only under the adoption's cache procedure; expect higher database load and lost legacy replay. It is not the authority for access-token revocations or owner ledgers.
- Outbox backlog resumes **at least once**. Restoring an older database loses later Inbox/ledger/processed markers although an email or other external side effect may already have happened. Consumers and downstream operations must remain idempotent; reconcile externally committed effects before bulk replay. Restored leases may delay claims up to their remaining lease time.
- Revocations recorded **after the snapshot are lost**. An access token issued before the snapshot, revoked afterwards and still unexpired can authenticate again when its JTI row is absent. `JwtService` bounds it by the configured `AccessTokenMinutes` from original issue (default **15 minutes**, not an extra 15 minutes added at restore); `IdentityModule` validates lifetime with zero skew and then queries the restored denylist. An approved fleet-wide rotation of **`JwtSettings:Secret` on restore**, removing old validators before reopening ingress, invalidates those old signatures. Rewinding clocks or configuring longer lifetimes invalidates the 15-minute default bound. Refreshed/revoked session state after the snapshot is also lost; signing-key rotation alone does not invalidate restored refresh-token hashes. The security owner must decide session invalidation/reconciliation before traffic resumes.

### Adoption record (required, no template objectives)

| Field | Approved value |
|---|---|
| Database/object-store RPO and consistent recovery-point selection | `<adoption-specific value>` |
| RTO, data volume, recovery bandwidth and validated timing/headroom | `<adoption-specific value>` |
| Backup schedule, retention/legal holds, encryption, locations and access owner | `<adoption-specific value>` |
| Key ring/certificate/private-key and secret recovery custody | `<adoption-specific value>` |
| Revoked-access/refresh-session handling and JWT rotation approval | `<adoption-specific value>` |
| Tested fleet/workload/connection capacity and cache-outage headroom | `<adoption-specific value>` |
| Per-dataset retention/archival/legal-deletion approvals | `<adoption-specific value>` |
| Outbox delivery, dead-letter, stale-pass and database-capacity alert thresholds | `<adoption-specific value>` |
| Single migration authority, SQL/lock budget and old/new compatibility window | `<adoption-specific value>` |
| Rehearsal date, isolated environment, exact commands, results, gaps and approver | `<adoption-specific value>` |

Use the [restore runbook](runbooks.md#restore-from-backup) during an incident and the [deployment checklist](deployment-checklist.md) before promotion. Record unavailable evidence explicitly; a successful small local dump/restore does not satisfy these adoption fields.
