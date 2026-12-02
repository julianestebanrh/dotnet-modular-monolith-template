# Production Operations Runbooks

Use these runbooks to stabilize the service first, then collect evidence for the owning team. They are intentionally provider-neutral: replace every `<adoption-specific value>` with the approved platform, alerting, logging, and incident-management details for this deployment.

## Quick path

1. Confirm the affected environment, deployment version, and incident owner.
2. Check `GET /health/live`. If it fails, treat the process as unavailable.
3. Check `GET /health/ready`. A ready failure means PostgreSQL is unavailable to the application; Redis and Hangfire degradation alone do not make this endpoint fail.
4. Record the deployment version, health responses, relevant timestamps, and request or correlation identifiers in `<incident record location>`.
5. Use the matching runbook below. Do not expose secrets in tickets, logs, shell history, or source control.

## Operating boundaries

| Area | Operator contract |
|---|---|
| Liveness | `/health/live` reports whether the process is alive. It is not a dependency check. |
| Readiness | `/health/ready` requires PostgreSQL. Redis and Hangfire may be degraded while readiness remains successful; their checks time out after 2 seconds and then report Degraded, so a dependency that accepts connections but never answers cannot hold the probe open. |
| Background work | The Outbox processor runs every 10 seconds. A failed message is retried with exponential backoff (10 s doubling to a 15-minute cap, ±20 % jitter; 10 attempts, about 50 minutes) and then dead-lettered (`dead_lettered_on_utc`). Dead letters are kept 30 days and can be replayed by an operator. Delivery is at least once; do not assume exactly-once execution. |
| Hangfire access | The dashboard is at `/hangfire` and requires an Admin role. Use an approved Admin account; do not weaken authorization for incident response. |
| Configuration | Production startup requires an HTTPS `AppSettings:BaseUrl`, a valid JWT secret, and at least one `ForwardedHeaders:KnownProxies` or `ForwardedHeaders:KnownNetworks` entry. |

## Deploy health failure

### Detection

- A new deployment does not become live, or `GET /health/live` fails.
- `GET /health/ready` fails after deployment, especially while `/health/live` succeeds.
- Startup or deployment logs show configuration or migration failure.

### Safe immediate actions

1. Stop further promotion of the same release.
2. Capture the deployment version and startup logs through `<log/telemetry provider>`.
3. Validate non-secret configuration presence and format: HTTPS `AppSettings:BaseUrl`, valid JWT secret supplied outside source control, and a non-empty trusted forwarded-header proxy or network list.
4. If the release includes migrations, confirm the generated SQL was reviewed and identify the last successfully applied migration. Do not edit or roll back a deployed migration.
5. If the prior application version is compatible with the current schema and the adoption has an approved rollback procedure, use that procedure.

### Verification

- `GET /health/live` succeeds.
- `GET /health/ready` succeeds after PostgreSQL is reachable.
- Run `BASE_URL=https://your-app.example.com ./scripts/smoke-test.sh` from an approved operator environment, replacing the example URL.
- Confirm startup logs contain no unresolved migration or configuration validation failures.

### Escalation and rollback boundary

Escalate to the application owner when startup validation, migrations, or application errors persist. Escalate to the database owner when PostgreSQL remains unavailable. Roll back application binaries only through the adoption-approved mechanism and only after schema compatibility is confirmed. Database recovery is forward-only: ship a compensating migration rather than relying on a down migration.

## Failed migration at startup

### Detection

- A new instance never serves readiness and logs a migration exception or DDL lock timeout.
- A waiting instance logs `Waiting for the startup migration lock` at Information, then `Acquired startup migration lock after waiting ... ms` on acquisition. A bounded wait expiring raises `Timed out waiting for the startup migration lock. Check the migration holder and StartupMigrations:LockTimeoutSeconds.`
- Deployment shows mixed schema histories or duplicate-relation errors, especially with old binaries lacking the startup lock.

### Safe immediate actions

1. Stop promotion and additional migrator starts. Capture release, context, migration identifier, error type and lock timing through `<adoption-specific value>`; never capture connection strings or row contents.
2. Have the database owner inspect each context's actual migration history/schema and active locks. Startup now serializes migrations **and seeding** on a session advisory lock; check `StartupMigrations:LockTimeoutSeconds` (default 300, required positive), direct/session-stable connectivity and the [rollout limits](scaling-and-recovery.md#migration-rollout-contract). PgBouncer transaction pooling is not supported. For a stuck holder, inspect `pg_locks` where `locktype = 'advisory'` and `granted`, join `pid` to `pg_stat_activity`, and scope to the target database and bigint key `0x4D4D537461727475` (high 32 bits in `classid`, low bits in `objid`, `objsubid = 1`). Inspect holder state, transaction/query start times and `wait_event_type`/`wait_event`; identify its deployment and any DDL blockers with the owner. The holder may be idle on this dedicated connection while migrations run on other connections. Retrying clients use `pg_try_advisory_lock`, so need not appear as waiting advisory locks. Do not copy query text containing credentials/data into tickets, kill sessions blindly or assume an idle lock holder is abandoned; only the database/application owners may approve a targeted intervention after evaluating partial effects.
3. Identify the transaction boundary: ordinary PostgreSQL migration work rolls back on failure, but earlier committed migrations/contexts remain; transaction-suppressed/manual SQL may leave partial effects. Do not infer a clean schema from a failed process.
4. Use a reviewed compensating forward migration or an approved serialized retry only after actual state and old/new compatibility are understood. Never edit shipped migration/history rows, delete tables or use a down migration to force startup.

### Verification

- All enabled contexts have the intended applied migrations, and roles/permission claims are complete without duplicates.
- The designated instance starts and `/health/ready` succeeds within `<adoption-specific value>`; expand replicas only after that check.
- Old/new compatible request paths and Outbox processing work without sustained DDL blocking/errors; run the approved smoke test.

### Escalation

Escalate to database/application owners for partial effects, lock contention, unsafe SQL or compatibility uncertainty. Binary rollback requires current-schema compatibility and never repairs database state. Recovery from backup is a separate owner-approved data-loss decision, not a routine migration rollback.

## Restore from backup

### Detection

- The database owner confirms unrecoverable loss/corruption or approves recovery to an earlier point.
- A planned rehearsal requires evidence that backups are readable and compatible.

### Safe immediate actions

1. Obtain database, application and security owner approval through `<adoption-specific value>`. Record approved recovery point, RPO/RTO and expected loss; do not invent objectives during the incident.
2. Stop/drain writers and workers using the approved platform procedure; isolate the recovery destination from traffic and real SMTP/PDF/downstream side effects. Rehearsals use **new isolated infrastructure only**, never an existing database. Use the [repeatable test](scaling-and-recovery.md#reproduce-the-isolated-rehearsal) for the template's limited local proof.
3. Restore all module schemas, shared, histories and Hangfire from the same point, plus consistent object bytes/file references. Recover the Data Protection ring and its protecting certificates/private keys and compatible secret-store configuration. A database-only backup cannot restore objects or secret custody.
4. Reconcile post-snapshot external side effects and lost Inbox/ledger markers with owners before replaying Outbox/Hangfire. Do not delete markers/leases or manually rewrite file state to force progress.
5. Have the security owner approve JWT-secret rotation and restored refresh-session handling before ingress reopens. Lost post-snapshot revocations can resurrect still-valid tokens up to their remaining configured access lifetime (default at most 15 minutes from original issue); rotating the signing secret does not invalidate restored refresh tokens. See the [security consequences](scaling-and-recovery.md#restore-set-and-security-consequences).

### Verification

- Record exact restore commands, exit codes, selected recovery point, row/key and object checks, elapsed times and missing evidence in `<adoption-specific value>` without secrets.
- Start compatible binaries in isolation; verify histories, role permissions, health/readiness, pre-existing user login, pre-backup Data Protection unprotect, revocation checks and authorized object downloads.
- Reconcile pending/dead-lettered work and real external outcomes before staged worker/traffic resumption; watch backlog, duplicates, errors and database load as Redis rebuilds.
- Compare measured loss/timing to the approved RPO/RTO; the small local rehearsal alone does not prove them.

### Escalation

Only the database/application/security owners approve promotion of a restored system. Missing certificate/object snapshots, unknown external effects, unacceptable session resurrection or failed verification require continued isolation and escalation, not a claim of recovery. Use the [recovery adoption record](scaling-and-recovery.md#adoption-record-required-no-template-objectives) to identify the accountable owner and gaps.

## PostgreSQL outage

### Detection

- `GET /health/live` succeeds but `GET /health/ready` fails.
- Application logs show PostgreSQL connection, timeout, authentication, or migration errors.
- Request failures correlate with database unavailability.

### Safe immediate actions

1. Declare dependency degradation in `<incident communication channel>`.
2. Preserve timestamps, error identifiers, and the affected database endpoint name; do not record connection strings or credentials.
3. Engage `<database provider or database operations team>` using its approved incident procedure.
4. Avoid application restarts, manual schema changes, or direct data changes unless directed by the database recovery procedure.

### Verification

- The database owner confirms service recovery.
- `GET /health/ready` succeeds repeatedly over `<adoption-specific observation period>`.
- Application logs show successful database access without recurring transient-failure exhaustion.
- Run the smoke test when the incident impact or recovery procedure requires end-to-end validation.

### Escalation and rollback boundary

Database failover, restore, data repair, and credential changes belong to the database owner and provider procedure. Escalate immediately for suspected data loss, corruption, or an unreviewed migration. Do not treat a successful process restart as evidence of database recovery.

## Redis degradation

### Detection

- Redis errors appear in `<log/telemetry provider>` while `/health/ready` remains successful.
- Authentication is unaffected by Redis outages: login, refresh, authenticated traffic and logout use PostgreSQL, including the durable JTI denylist. Logged-out access tokens still return `401` with Redis down.
- `/health/live` and `/health/ready` remain `200`: Redis reports Degraded, not Unhealthy. PostgreSQL must remain available.
- Cached reads and legacy Idempotency-Key replay fall back to the database/handler: Redis operations have a 500 ms deadline, then a process-local 30-second breaker skips Redis entirely. Expect higher database load and no replay during the outage; repeated legacy writes may execute again. A warning appears once per breaker opening, containing only the exception type.
- Cache-related application symptoms correlate with a Redis platform incident, where applicable to the adoption.

### Safe immediate actions

1. Confirm PostgreSQL readiness separately; Redis degradation does not by itself fail `/health/ready`.
2. Record cache impact without exposing keys, tokens, or connection details. Watch database load/connection saturation, handler latency/error rates, repeated legacy writes, and breaker-opening warnings. Query-cache fallback is not protection against an overloaded database.
3. Engage `<Redis provider or cache operations team>` according to the adoption procedure.
4. Do not disable rate limiting or token validation controls as an incident shortcut.
5. Check Redis capacity, connectivity and the adopter's cache eviction policy. No security-specific `noeviction` policy is required; revocations are in PostgreSQL, not Redis.

### Verification

- Redis provider health and application error rates return to the expected baseline defined by `<adoption-specific service objective>`. After the 30-second cool-down, the next operation probes Redis and normal caching/replay resumes if healthy. Confirm database load and request latency recover. Failed best-effort invalidations can leave pre-outage entries readable until their original TTL expires (query entries are bounded by `CacheDuration`, legacy replay by 30 minutes); account for this staleness during recovery.
- Using approved non-production credentials or the approved production verification method, verify an unrevoked token authenticates, logout completes, and the logged-out access token is rejected with `401`, both during the outage and after recovery.
- Check the daily Identity `cleanup-revoked-access-tokens` job separately if revocation-table growth is unexpected; it retains a one-hour margin after token expiry. Never delete live revocations as cache recovery.
- `/health/live` and `/health/ready` remain successful.

### Escalation and rollback boundary

Unexpected token-revocation failures are an Identity/PostgreSQL incident, not expected Redis degradation; escalate to the security owner. Redis recovery, topology changes, and data restoration require the provider-specific procedure. Application rollback is appropriate only when a release caused the degradation and schema compatibility is established.

## Stuck or failed Hangfire or Outbox processing

### Detection

- An Admin observes failed, queued, or recurring-job problems at `/hangfire`.
- Expected asynchronous effects are delayed beyond the normal 10-second Outbox processing interval.
- Logs show Outbox handler failures, retries, or messages processed as dead-lettered with an error.
- Outbox metrics alert (stale `last_pass_timestamp`, growing `oldest_pending_age`, any `failed` increase); see [Outbox observability](outbox-observability.md).

### Safe immediate actions

1. Access `/hangfire` only with an approved Admin account and capture job identifiers, timestamps, failure messages, and deployment version.
2. Determine whether the issue is scheduler execution, Outbox dispatch, or the downstream handler/dependency. Keep this distinction in the incident record.
3. Check PostgreSQL readiness before treating the issue as an application-only background-processing failure.
4. Do not manually delete or edit Outbox, Inbox, or Hangfire records. Do not replay a message until the owning team confirms handler idempotency.
5. List dead letters with `GET /api/v1/admin/outbox/dead-letters?take=50` (permission `outbox:manage`, Admin role). The list never returns payloads.
6. After the cause is fixed and the owner approves, replay one message with `POST /api/v1/admin/outbox/dead-letters/{id}/replay`. It resets the retry budget; handlers already recorded in the Inbox are skipped and the rest run again. Credential-bearing events (`Replayable: false`) were redacted and answer 409: the user repeats the original request (resend confirmation, forgot password). Every replay is audited like any other command.

### Normal shutdown and abrupt termination

- On cooperative shutdown, the processor stops before the next message/context, finishes all consumers of the current message without injecting shutdown cancellation, persists its outcome, and clears leases for the entire claimed batch. Unstarted messages keep their retry count, error and processed timestamp unchanged and are immediately eligible on another instance. A cancelled pass returns normally; real handler failures still use the configured backoff/dead-letter rules.
- An early-stopped batch logs one Information entry: `Outbox pass stopped for shutdown with N messages left; leases released`. It contains a count, not message ids or content. Enable Information for the Outbox category to see it. It is emitted after the save; absence does not prove shutdown failed (there may have been no remainder).
- The completed work still contributes counters, duration and a backlog snapshot after persistence. `pending` includes released/unstarted work. The stopping process's `last_pass_timestamp` then stops advancing; this is normal during termination, not a new retry/dead letter. Correlate with deployment timestamps and healthy successor instances; see [Outbox observability](outbox-observability.md).
- SIGKILL, power loss, grace exhaustion, or a failed final save can leave five-minute leases; another instance can claim them after expiry. A handler that finished but was not marked in the Inbox may run again; if its Inbox mark committed but the Outbox save did not, redelivery skips that marked consumer. Delivery remains at-least-once, never exactly-once. Keep every consumer idempotent and do not clear leases or Inbox rows by hand.
- Check the [termination budget](../api-and-platform-operations.md#termination-budget-finish-one-outbox-message-not-the-batch): default Hangfire 150 s, host 180 s, Compose 210 s; Kubernetes also needs load-balancer/preStop drain allowance. SMTP has no overall handler deadline, so budget exhaustion is still possible. Preserve downstream/database availability while draining.

### Reading partial failures

- A message can have several consumers. `outbox_messages.error` reads `N of M handlers failed: <exception types> (attempt r/N)` (N = `Outbox:MaxRetries`); the matching `shared.inbox_messages` rows show which handlers already succeeded (`handler_type` = their `[InboxHandlerKey]`). Retries run only the handlers without an Inbox row.
- An error such as `Duplicate handler keys` means two handlers share an `[InboxHandlerKey]`: fix the keys in code; do not edit Outbox or Inbox rows.

### Verification

- The recurring Outbox processor is executing again.
- New Outbox work is dispatched within the expected interval.
- The owning team confirms how dead-lettered messages will be remediated or replayed without duplicating side effects, and the dead-letter list is empty or explained.
- Any affected business outcome is verified with the owning module; a cleared queue alone is insufficient.

### Escalation and rollback boundary

Escalate to the application owner for handler failures or persistent dead letters, and to the dependency owner for unavailable downstream services. Only the owning team may authorize replay or data correction because Outbox delivery is at least once. Roll back a release only after identifying it as the cause and checking database compatibility.

<!--#if (IncludePdf)-->
## Stuck or failed file generation

Applies to Files enabled with `--include-pdf`. Start with the file id, owner module and deployment version; do not collect model values, HTML, bearer URLs or exception text.

### Detection and where to look

| Symptom | Inspect |
|---|---|
| Request never becomes visible | Owner's request Outbox and `outbox_messages.error`; then `files.file_records` for Pending metadata. Check whether dispatch or enqueue failed. |
| Pending or Processing does not complete | Admin-only `/hangfire`: queued/running/failed `GenerateFileJob`, file-id argument, retry count and timestamps. Read record `status`, `updated_at` and configured `Files:Generation:ProcessingLeaseMinutes`. |
| Failed record or owner receives failure | Record `safe_error`, completion Outbox and owner consumer's Inbox/Outbox errors. Failed may still be awaiting retry; it is not proof of terminal completion. |
| Rendering unavailable or timing out | Internal Gotenberg `GET /health`, application `gotenberg` readiness check, service health and resource pressure. Check `Pdf:Gotenberg:*` and storage availability without recording secrets. |
| Ready metadata but download fails | Confirm current storage provider matches the recorded provider and the object exists. Reads return a safe storage error; they do not regenerate. |

### Safe immediate actions

1. Separate owner request dispatch, Files generation, and owner completion consumption. Check PostgreSQL readiness and the relevant `outbox_messages.error` in each module; a successful Hangfire job alone does not prove owner completion.
2. Restore Gotenberg/storage connectivity or correct owner template/provider registration through a reviewed deployment. Keep Chromium network/JavaScript restrictions and private ingress intact. Never enable exception/HTML/model logging for diagnosis.
3. Classified transient failures use three total attempts (initial, retry 1, terminal retry 2). Permanent failures emit immediately. Inspect retry count and completion events before deciding to retry; the job's Hangfire attribute separately permits three retries for escaping exceptions.
4. A live Processing claim must not be bypassed. After worker shutdown, an expired lease permits a **later execution** to reclaim it; there is no periodic expiry sweep, but an execution that finds a live claim schedules one recovery run for the expiry time, so most abandoned claims recover without intervention. With the owning team's approval, use the dashboard's supported retry/requeue operation for the identified job after the cause is fixed and the lease is expired. Do not invent a public recovery endpoint.
5. Repeated execution reuses a valid Ready object; missing objects or a provider change can trigger regeneration and another Ready event. Confirm the owner's model/snapshot and idempotent completion behavior before authorizing recovery. A new request key means a new document, not a harmless replay.
6. Never edit status, timestamps, leases, Outbox, Inbox or Hangfire rows by hand, and never delete them to force replay. Escalate missing job records or dead-letter remediation to the application owner for a reviewed recovery procedure.

### Verification and escalation

- Gotenberg health and storage access recover without weakening security flags or exposing the service.
- The record reaches Ready or a terminal safe failure, Files completion dispatch succeeds, and the owner confirms the business result.
- An authorized owner download works, including Local's stream fallback. No sensitive content appears in telemetry or the incident record.
- Escalate template/provider problems to the owner module, generation/dispatch problems to the application owner, and service/storage outages to the platform owner. Follow [Files and PDF](../development/files-and-pdf.md) for exact states and failure messages.

<!--#endif-->
## Data Protection key loss or certificate rotation

### Detection

- Confirmation or reset links fail with an invalid-token response for every user after a deployment or restore.
- Outbox logs show failures to unprotect event fields (`Unable to unprotect outbox event fields.`) and messages dead-lettering.
- Production logs the warning that keys are persisted without encryption at rest.

### Safe immediate actions

1. Confirm all instances use the same database, the fixed application name, and the same key-protection certificate (`DataProtection:KeyProtection:CertificatePath`).
2. Do not delete rows from `shared.data_protection_keys`; restore the table and certificate from backup if they were lost.
3. Existing tokens are short-lived (15 and 60 minutes). If the ring cannot be recovered, users request new links after the key ring is recreated; unprocessed Outbox rows with encrypted fields cannot be decrypted and will dead-letter. Their owning team decides how to re-emit them. Do not edit `outbox_messages.content` by hand.

### Verification

- A new registration produces a working confirmation link.
- New Outbox rows show `enc:v1:` in the credential field and `[redacted]` after processing.

## JWT-secret rotation

### Detection

- A planned rotation window is approved, or the current signing secret is suspected to be exposed.
- Startup validation reports an absent, invalid, or too-short JWT secret.

### Safe immediate actions

1. Treat suspected exposure as a security incident and notify `<security incident contact>`.
2. Generate and store the replacement secret only in `<approved secret manager or deployment secret store>`; never add it to `appsettings.json`, source control, logs, tickets, or shell history.
3. Confirm the replacement satisfies startup validation: at least 32 bytes, with configured issuer, audience, and positive token lifetimes.
4. Coordinate the deployment and user-session impact with the security and application owners. A signing-key change invalidates tokens signed by the replaced key unless the adoption has a separately reviewed multi-key validation design.

### Verification

- The new deployment starts successfully and both health endpoints succeed.
- Newly issued tokens authenticate successfully through the approved verification flow.
- Old-token rejection and user reauthentication effects match the approved rotation plan.
- No secret value appears in source, deployment output, incident records, or telemetry.

### Escalation and rollback boundary

Only the security and application owners may approve rotation timing, emergency revocation, or rollback. Do not restore a known-compromised secret. If the new secret is operationally invalid, replace it with another approved secret and continue the incident process.

## Suspected rate-limit abuse

### Detection

- Elevated `429` responses, authentication failures, or traffic spikes appear in `<log/telemetry provider>`.
- Abuse targets authentication endpoints or a single client/account partition.
- Request source data is inconsistent with the trusted proxy configuration.

### Safe immediate actions

1. Preserve request timestamps, route, response status, and approved redacted client identifiers in `<incident record location>`.
2. Confirm Production has a populated `ForwardedHeaders:KnownProxies` or `ForwardedHeaders:KnownNetworks` configuration. An empty allowlist trusts every source and invalidates reliable client-IP partitioning.
3. Keep the global and endpoint rate-limit controls enabled. Do not increase limits, disable policies, or trust new proxy sources without security approval.
4. Engage `<security operations contact>` and `<network or edge provider contact>` using the adoption-specific abuse-response procedure.

### Verification

- Traffic and `429` rates return toward the baseline defined by `<adoption-specific service objective>`.
- Legitimate client traffic continues to reach `/health/live` and required API paths as expected.
- The trusted proxy or network configuration remains limited to approved infrastructure.

### Escalation and rollback boundary

Escalate immediately for credential-stuffing indicators, account takeover signals, or source-IP spoofing. Network blocking, WAF changes, and limit adjustments are adoption-specific security actions and require their approved change process. Do not roll back an application release unless evidence links it to the abuse-control failure.

## References

- [Deployment checklist](deployment-checklist.md)
- [API and platform operations](../api-and-platform-operations.md)
- [Identity and security](../development/identity-and-security.md)
- [Persistence and migrations](../development/persistence-and-migrations.md)
- [Outbox vs Hangfire](../architecture/outbox-vs-hangfire.md)
