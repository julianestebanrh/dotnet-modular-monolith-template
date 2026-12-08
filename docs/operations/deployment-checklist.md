# Production Deployment Checklist

Use this checklist for every production deployment. Complete adoption-specific fields before the first release: `<deployment mechanism>`, `<log/telemetry provider>`, `<incident communication channel>`, and `<approved rollback procedure>`.

## Pre-deploy

### Release and change review

- [ ] Record the release version, change summary, operator, and planned deployment window in `<change record location>`.
- [ ] Identify whether the release includes database migrations and the affected module schemas.
- [ ] Review generated migration SQL with the owning team before production.
- [ ] Confirm every previously deployed migration remains unchanged; production schema history is forward-only.
- [ ] Define the compensating forward migration path for an incorrect migration. Do not plan a down-migration rollback.

### Security automation and reporting

- [ ] Replace every [SECURITY.md](../../SECURITY.md) placeholder before publishing; approve the security contact, supported versions, acknowledgement/triage/disclosure targets and research/safe-harbor terms.
- [ ] Enable/adapt the chosen provider's [dependency security gate](security-automation.md), require it in branch protection and assign an owner to weekly scan failures. Confirm access to the vulnerability feed; an incomplete scan is not a pass.
- [ ] Enable host-side secret scanning/push protection and private vulnerability reporting where supported; record the adopter's static-analysis and verified action-SHA pinning decisions. These settings are not provisioned by the template.
- [ ] Review pending dependency updates and compatibility holds, define severity-specific triage and patch targets, and record any justified advisory exception with an owner and expiry.

### Scaling, migration rollout and recovery

- [ ] Complete the [adoption record](scaling-and-recovery.md#adoption-record-required-no-template-objectives): fleet/workload/connection capacity, alert thresholds, dataset retention, backup schedule/retention and RPO/RTO are approved adopter values, not template defaults.
- [ ] Verify a coordinated backup of every module/shared schema, migration history and Hangfire, the Data Protection ring/protecting certificates and compatible secrets; align object-storage snapshots with file metadata/owner references.
- [ ] Repeat the isolated [dump/restore rehearsal](scaling-and-recovery.md#reproduce-the-isolated-rehearsal); record exact commands/results and gaps. Separately rehearse production-sized recovery, certificates, object bytes, permissions and external-effect reconciliation before claiming recovery objectives.
- [ ] Review additive-first/expand-contract SQL against both old and new readers/writers. Do not drop/rename a column in the release that stops using it; delay contract changes until old binaries/jobs and the rollback window are gone.
- [ ] Verify startup uses a direct PostgreSQL or session-pooling connection, never PgBouncer transaction pooling. Every API serializes all migrations and seeding with a dedicated session advisory lock. Configure positive `StartupMigrations:LockTimeoutSeconds` (default 300; environment `StartupMigrations__LockTimeoutSeconds`) to cover preceding holders plus slow migration time; timeout aborts startup. Keep advisory keys distinct from other apps sharing the database. For the first rollout, serialize/drain old binaries' starts because they lack the lock; split-context databases need separate coordination. Verify histories, role permissions and readiness before promotion. A separate migration job requires an explicit adopter-owned startup/credential/coordination change.
- [ ] Confirm all instances share the key ring/certificate and durable objects (shared Local volume or the same S3-compatible provider/bucket/prefix). Test rate-limit budgets across N replicas and database headroom with the cache cold/unavailable; aggregate Outbox gauges with max per context.
- [ ] Approve restore-time JWT rotation/session reconciliation and at-least-once Outbox replay handling. A snapshot loses subsequent revocations/Inbox/ledger markers; do not resume external side effects without owner approval.

### Production configuration

- [ ] `AppSettings:BaseUrl` is an absolute HTTPS URL.
- [ ] The JWT secret is supplied through `<approved secret manager or deployment secret store>`, is valid for startup, and is never committed to source.
- [ ] JWT issuer, audience, and positive token lifetimes are configured.
- [ ] At least one production trusted-forwarder entry is configured in `ForwardedHeaders:KnownProxies` or `ForwardedHeaders:KnownNetworks`.
- [ ] `DataProtection:KeyProtection:CertificatePath` points to a PKCS#12 certificate (password from `<approved secret manager or deployment secret store>`) so the key ring in `shared.data_protection_keys` is encrypted at rest; all instances share the same certificate.
- [ ] `IdentityTokens` lifetimes match the product decision (defaults: confirmation 15 minutes, reset 60 minutes).
- [ ] When enabling `Outbox:EncryptSensitiveFields` on an existing system, every instance already runs a version that can decrypt `enc:v1:` fields.
- [ ] If `Storage:Provider` is set, `Storage:S3:AccessKey` and `SecretKey` (or the `Local` root volume) come from `<approved secret manager or deployment secret store>`, the S3 identity is limited to its bucket, and bucket encryption, versioning and lifecycle follow the retention policy.
- [ ] Connection strings and other credentials are supplied outside the repository.
- [ ] No secret value appears in source, configuration files tracked by Git, deployment manifests tracked by Git, logs, tickets, or command history.

<!--#if (IncludePdf)-->
### Files and PDF configuration

- [ ] With `--include-pdf`, configure `Storage:Provider` and `Pdf:Gotenberg:BaseUrl`; missing values fail startup even without registered owner templates. Validate provider options and the 1–240 minute Processing lease (default 10).
- [ ] Supply S3 storage credentials through the approved secret store, or mount a persistent Local root accessible to the API identity. Confirm the configured provider matches existing file records; changing the provider does not migrate objects.
- [ ] Keep Gotenberg internal-only: no public ingress, load-balancer route or publicly bound host port. Compose uses loopback; production must enforce equivalent isolation.
- [ ] Keep `--chromium-deny-public-ips=true --chromium-deny-private-ips=true --chromium-disable-javascript=true` unchanged; assets are uploads, never fetched URLs. Keep the image version/digest synchronized with contract tests.
- [ ] Preserve the host's `RemoveAllResilienceHandlers()` callback for rendering and health clients; review deadline, memory/size limits and concurrency before increasing defaults.
- [ ] Confirm owners register templates/model providers, authorize scoped model reads/downloads, handle both completion events idempotently, and never log HTML, models or exception text. See [Files and PDF](../development/files-and-pdf.md).

<!--#endif-->
### PostgreSQL revocation and disposable Redis cache

- [ ] Apply the additive Identity `AddRevokedAccessTokens` migration before enabling new writers/validators; review its primary key and expiry index. Plan a coordinated transition from Redis revocations: drain old validators and invalidate outstanding tokens, or provide a separately reviewed backfill. Do not mix old/new denylist readers during rollout without that plan.
- [ ] Confirm PostgreSQL backups/restores preserve `identity.revoked_access_tokens`. Authentication performs one indexed lookup per valid token; include this load in database capacity planning.
- [ ] Confirm the daily `cleanup-revoked-access-tokens` Hangfire job is registered; it deletes only rows expired more than one hour ago and logs the count.
- [ ] Redis is cache-only: choose capacity, network security and eviction policy for disposable query/replay entries. `noeviction` is no longer a security requirement.
- [ ] Exercise startup, outage and recovery with Redis unreachable: login/refresh/authenticated reads/logout still work, logged-out access tokens return `401`, and health endpoints return `200` (Redis readiness Degraded). Expect higher database load and no legacy replay during the outage; owner-ledger guarantees are unaffected.

### Termination budget

- [ ] Review `TerminationBudget:HangfireShutdownSeconds` (default 150) and `TerminationBudget:HostShutdownSeconds` (default 180). Startup requires Hangfire > 120 s SMTP network baseline and host > Hangfire; environment overrides use `TerminationBudget__...`.
- [ ] Inventory every consumer's end-to-end deadline and final Inbox/database overhead; require Hangfire > the longest full current-message completion budget. Notifications has no overall handler deadline, so the 120 s MailKit socket timeout alone is not completion proof. Record the advisory and rehearse slow SMTP shutdown.
- [ ] Keep platform stop grace above the host timeout with margin: full-stack Compose supplies `stop_grace_period: 210s` (180 + 30). Docker's default 10 s can kill mid-message. Align this setting whenever application budgets change.
- [ ] For Kubernetes, explicitly set `terminationGracePeriodSeconds`; reference 240 s = up to 30 s load-balancer/preStop drain + 180 s host + 30 s margin. Adapt to the actual ingress, whose endpoint removal must propagate before SIGTERM; preStop consumes the same grace window. Do not assume dependency readiness supplies a shutdown drain signal.
- [ ] Confirm SIGTERM reaches the exec-form `dotnet` process and dependencies remain available until shutdown finishes. Rehearse an in-flight Outbox stop: current message completes, unstarted leases are released, successor work progresses with no shutdown-induced retries. Consumers remain idempotent for abrupt-kill redelivery; see the [runbook](runbooks.md#normal-shutdown-and-abrupt-termination).

### Readiness to operate

- [ ] PostgreSQL owner and `<database recovery procedure>` are available for the deployment window.
- [ ] An approved Admin account can access `/hangfire`; do not relax its Admin authorization.
- [ ] `<log/telemetry provider>` is available to the deployment operator.
- [ ] The owner knows the escalation contacts for application, database, cache, and security incidents.
- [ ] The operator understands that `/health/live` checks process liveness, while `/health/ready` requires PostgreSQL and may remain healthy during Redis or Hangfire degradation.

## Deployment

- [ ] Start deployment through `<deployment mechanism>` and record the start time.
- [ ] Monitor startup and migration logs through `<log/telemetry provider>`.
- [ ] Stop promotion if startup validation fails for `AppSettings:BaseUrl`, JWT configuration, or trusted forwarded-header configuration.
- [ ] Stop promotion if a migration fails. Preserve evidence and use a compensating forward migration; do not edit deployed migration history.
- [ ] Confirm the deployed process returns success from `GET /health/live`.
- [ ] Confirm `GET /health/ready` returns success after PostgreSQL is reachable.
- [ ] Check `/hangfire` with an approved Admin account for obvious recurring-job or failed-job symptoms when the adoption procedure permits it.

## Post-deploy

- [ ] Run `BASE_URL=https://your-app.example.com ./scripts/smoke-test.sh` from an approved operator environment, replacing the example URL with the deployed HTTPS base URL.
- [ ] Record the smoke-test result and relevant request or correlation identifiers in `<change record location>`.
- [ ] Confirm logs and telemetry show no sustained startup, PostgreSQL, Redis, authentication, rate-limit, or Outbox-processing errors.
- [ ] Confirm expected asynchronous work is progressing. The Outbox processor runs every 10 seconds, retries with exponential backoff and dead-letters after `Outbox:MaxRetries`; `GET /api/v1/admin/outbox/dead-letters` is empty or explained.
- [ ] Confirm `GET /health/live` and `GET /health/ready` remain successful over `<adoption-specific observation period>`.
- [ ] Communicate completion through `<incident communication channel>` or the adoption-specific release process.

<!--#if (IncludePdf)-->
- [ ] For Files-enabled deployments, verify internal Gotenberg `/health` and the `gotenberg` readiness entry, then confirm an approved owner generation request, completion delivery and authorized download. Use the [generation runbook](runbooks.md#stuck-or-failed-file-generation) for stuck work; never repair rows manually.

<!--#endif-->
## Rollback

- [ ] Pause further promotion and record the failure evidence, deployment version, and timestamps.
- [ ] Determine whether the prior application version is compatible with the current forward-only schema.
- [ ] Use `<approved rollback procedure>` only when compatibility is confirmed.
- [ ] Do not roll back database schema through an unreviewed down migration. Create and deploy a compensating forward migration when schema correction is required.
- [ ] After rollback or corrective deployment, verify `GET /health/live`, `GET /health/ready`, logs/telemetry, Hangfire access where applicable, and the smoke test.
- [ ] Escalate suspected data loss, secret exposure, authentication regression, or rate-limit bypass to the owning security or platform team.

## References

- [Production operations runbooks](runbooks.md)
- [API and platform operations](../api-and-platform-operations.md)
- [Identity and security](../development/identity-and-security.md)
- [Persistence and migrations](../development/persistence-and-migrations.md)
