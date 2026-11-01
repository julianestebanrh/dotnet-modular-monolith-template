# Production Deployment Checklist

Use this checklist for every production deployment. Complete adoption-specific fields before the first release: `<deployment mechanism>`, `<log/telemetry provider>`, `<incident communication channel>`, and `<approved rollback procedure>`.

## Pre-deploy

### Release and change review

- [ ] Record the release version, change summary, operator, and planned deployment window in `<change record location>`.
- [ ] Identify whether the release includes database migrations and the affected module schemas.
- [ ] Review generated migration SQL with the owning team before production.
- [ ] Confirm every previously deployed migration remains unchanged; production schema history is forward-only.
- [ ] Define the compensating forward migration path for an incorrect migration. Do not plan a down-migration rollback.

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
### Redis denylist contract

- [ ] Redis uses `maxmemory-policy noeviction`, with capacity monitoring, and is not shared with an evicting cache. Denylist TTL equals remaining token life; any other policy (including `volatile-*`) can silently un-revoke tokens. Separate database numbers do not isolate eviction.
- [ ] AOF and a persistent data volume are configured and recovery is verified. Accept explicitly that AOF `everysec` can lose about one second of revocations on a crash; restarting without persistence loses all revocations, with exposure bounded by `JwtSettings:AccessTokenMinutes` (15 by default).
- [ ] Operators and clients understand fail-closed `503 application/problem+json` with `Retry-After: 1`, the one-second denylist deadline, and DB-first logout retry after a write failure. No fail-open mode is supplied; any adopter change requires its own security decision.
- [ ] Exercise Redis outage and recovery on isolated infrastructure: requests carrying a token return `503`, while requests without a token and the health endpoints remain up, recovered logout succeeds, and a logged-out access token returns `401`. Readiness remains Degraded=`200` to retain other useful traffic, not to certify authentication health.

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
- [ ] Confirm expected asynchronous work is progressing. The Outbox processor runs every 10 seconds and retries three times before dead-lettering failures.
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
