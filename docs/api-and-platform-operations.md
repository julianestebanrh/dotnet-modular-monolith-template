# API and Platform Operations

Read this before modifying endpoint registration, local runtime configuration, deployment workflows, or release automation.

## API versioning and endpoints

`Asp.Versioning.Http` uses URL-segment versioning. `EndpointExtensions.MapEndpoints()` creates `api/v{version:apiVersion}`; endpoint files always register relative routes.

```csharp
app.MapPost("auth/login", ...);        // /api/v1/auth/login
// Never: app.MapPost("api/v1/auth/login", ...);
```

- Default version is 1.0 (`AssumeDefaultVersionWhenUnspecified = true`).
- `api-supported-versions` reports supported versions.
- The URL is the only version reader: no query-string or header versioning.
- Add a v2 group in `MapEndpoints()` and register v2 endpoints there; leave v1 endpoints unchanged.
- `IEndpoint` implementations are assembly-scanned. `NamingConventionTests.Endpoints_ShouldEndWithEndpoint_AndBeSealed` enforces the convention.

## Aspire, Hangfire, and Docker

Aspire supplies Postgres through `ConnectionStrings__appdb` and Redis through `ConnectionStrings__redis`; never hardcode them. The Hangfire dashboard is `/hangfire` in every environment and requires the Admin role through `HangfireRoleAuthorizationFilter`. Scalar is `/scalar/v1` only in Development. Hangfire PostgreSQL storage creates `HangfireSchema` on startup; do not create it manually.

Without the Aspire workload:

```bash
docker compose up -d
dotnet run --project src/Api --launch-profile docker
```

The Docker profile uses `ASPNETCORE_ENVIRONMENT=Docker` and `appsettings.Docker.json` for localhost database and Redis endpoints. This default Compose/Aspire setup is local development infrastructure, not a production security baseline.

### Full-stack reference: required credentials, not production readiness

`docker-compose.full.yml` is a **local-only reference**, even though the API runs with `ASPNETCORE_ENVIRONMENT=Production`. It is not a staging/production deployment recipe and will not necessarily start with credentials alone: Production validation still applies. Docker/Aspire service names and connection-string keys remain unchanged.

1. Inject `POSTGRES_USER`, `POSTGRES_PASSWORD` and `JWT_SECRET` from your operator environment or secret manager. There are no database credential defaults; unset **or empty** values fail Compose interpolation. The JWT signing secret must also satisfy startup validation (at least 32 bytes). Do not paste real values into source, commands saved in shell history, CI output or this guide.
2. Supply additional API configuration through a private deployment override/runtime secret injection. Review the gates below before starting. Database values interpolated into `ConnectionStrings__appdb` must be valid Npgsql connection-string values; if values require quoting/escaping (for example semicolons), override the complete connection string using your deployment's secret mechanism.
3. Validate without rendering secrets, then start only the configured local reference:

```bash
# Assumes credentials and the additional runtime settings have already been supplied.
docker compose -f docker-compose.full.yml config --quiet
docker compose -f docker-compose.full.yml up --build
```

`config --quiet` checks interpolation and Compose structure, **not** application startup or dependency security. Plain `docker compose config` renders credentials: do not publish its output. Environment injection avoids checked-in defaults but is not a secret store; Docker inspection can expose container environment variables. Protect operator access and inject/mount runtime secrets with your deployment platform. Do not use build arguments for secrets.

### Database privileges and persistent volumes

The official PostgreSQL image creates `POSTGRES_USER` as a **bootstrap superuser** when initializing a new volume. This reference deliberately reuses that account for the API and its startup migrations; replacing `postgres/postgres` is **not a fully least-privilege role model**. No new provisioning framework or automatic role separation is included.

| Role | Adopter responsibility before production |
|---|---|
| Bootstrap/owner | Provision the database and schema ownership with a restricted administrative workflow; keep these credentials out of the running API. |
| Migration | Review module-owned forward migration SQL and grant deployment-time DDL rights deliberately. The current API runs migrations and Hangfire schema initialization on startup; separating this identity requires an adopter-owned rollout/startup change, not just changing the password. |
| Runtime | Establish a non-superuser identity with only the required schema/table/sequence and background-job permissions; validate Outbox/Inbox, Identity, audit, Data Protection and Hangfire paths under those grants. |

`POSTGRES_USER`/`POSTGRES_PASSWORD` initialize an **empty** `postgres_data` volume only. Changing environment values does not rotate existing database credentials or recreate roles; coordinate database-side rotation and API connection updates. Preserve existing data, test backups/restores, and never delete volumes as a password-reset procedure. See [persistence and migrations](development/persistence-and-migrations.md).

### Production gates the reference does not supply

- **Ingress and identity:** configure TLS termination, an HTTPS `AppSettings__BaseUrl`, explicit trusted `ForwardedHeaders__KnownProxies__0` or `ForwardedHeaders__KnownNetworks__0`, and valid JWT settings. Do not bypass [identity/security validation](development/identity-and-security.md) to make the example boot. The API's `5000:8080` binding is not a hardened ingress.
- **Mail and encryption:** supply a reachable production SMTP service with its required credentials/TLS policy; the reference's localhost SMTP default is not a mail service in the API container. Persist and protect the shared Data Protection key ring, mounting the production certificate at runtime and injecting its password outside the image. See [email templates](development/email-templates.md) and [key protection](development/persistence-and-migrations.md#data-protection-key-ring).
- **Redis:** this reference uses an unauthenticated Redis service on the Compose network with AOF, explicit `maxmemory-policy noeviction` and a named volume. It is not public-facing and must not be exposed as-is. Authentication/ACLs, TLS/network isolation, capacity, persistence/backup/recovery and eviction policy are adopter-owned production gates. Redis also holds access-token revocations, not only disposable query cache entries: losing or evicting a revocation can re-admit a logged-out token until expiry. AOF `everysec` may lose about one second of revocations on a crash; restarting without persistence loses all of them, with exposure bounded by `JwtSettings:AccessTokenMinutes` (15 by default). Any eviction policy other than `noeviction` (including `volatile-*`) can silently un-revoke TTL-bearing denylist keys; do not share this instance with an evicting cache. Denylist failures are fail-closed, bounded to a one-second operation deadline and mapped to `503` + `Retry-After: 1`; readiness remains Degraded=`200` for unaffected work. No fail-open mode is supplied. See the [denylist contract](development/identity-and-security.md#redis-denylist-availability-and-durability) and [recovery runbook](operations/runbooks.md#redis-degradation). AOF plus a volume is not proof of failover or zero data loss.
- **Operations:** establish role separation, secret rotation, private dependency networks, resource limits, dependency readiness, monitoring and restore/rollout rehearsals. Passing structural tests or a local Compose check is not live production certification.

### Build context and runtime inputs

The Dockerfile uses SDK-to-runtime multi-stage builds, a non-root user, and project-file-first copy order for restore-layer caching. `.dockerignore` excludes root/nested `.env` and `.env.*`, conventional secret/certificate paths and key formats, local settings/Compose overrides, VCS/IDE/Aspire/agent state, and .NET/npm/test/publish outputs **before** `COPY . .`. Never keep required build assets in those local-only paths; mount private certificates and configuration at runtime instead.

Tracked project/solution/build properties, source, migrations, checked-in non-secret `appsettings*.json`, Liquid templates, compiled email HTML, PDF assets and optional module inputs remain available. These exclusions are a defense against conventional local paths, not a scanner for arbitrary secret names or values. Keep tracked configuration non-secret and review new local storage/output paths before building.

`ContainerHardeningTests` keeps deterministic structural guards in the architecture suite and validates required credentials/service wiring through `docker compose config` when the Compose CLI is available. Compose cases explicitly skip when the CLI is absent; neither ordinary unit nor architecture runs require a Docker daemon.

For public build-context proof, use a separate local functional check: create an isolated **synthetic filesystem directory**, copy only `.dockerignore`, add a `FROM scratch` / `COPY . /` Dockerfile and dummy files at representative excluded and required-input paths, then export to another isolated directory:

```bash
# Both paths must point to dedicated synthetic test directories, NEVER the repository.
docker build --pull=false --network=none \
  --output="type=local,dest=$SYNTHETIC_OUTPUT" "$SYNTHETIC_CONTEXT"
```

Assert that excluded dummy files are absent and required inputs remain byte-identical. Do not use a stdin-tar build as the ignore oracle: the observed tar-input path did not apply these exclusions. This check needs a local daemon but no base-image pull or running application; never send the actual repository, local secret files or rendered secret configuration as test input.

<!--#if (IncludePdf)-->
### Optional Files and PDF runtime

`--include-pdf` adds Files and the internal Gotenberg service. Compose binds `127.0.0.1:3000:3000` and checks `/health`; Aspire supplies `Pdf__Gotenberg__BaseUrl` from its assigned endpoint and waits for health. Neither setup authorizes public access: never expose Gotenberg through public ingress. Keep `--chromium-deny-public-ips=true --chromium-deny-private-ips=true --chromium-disable-javascript=true` and the version/digest pin unchanged unless deliberately upgrading with contract tests.

Files requires `Storage:Provider` and `Pdf:Gotenberg:BaseUrl` at startup. Development defaults to Local storage; the Docker launch profile needs an explicit provider and provider-specific settings (including a root for Local). `docker-compose.full.yml` does not supply Gotenberg or Files' storage/rendering settings; provision them separately. The renderer's default deadline is 30 seconds and its request/PDF caps are 25 MB. The API removes ServiceDefaults resilience from both rendering and health clients so the HTTP layer neither retries render POSTs nor cuts them short at the global 10-second attempt timeout.

The `gotenberg` readiness check reports Degraded when the service is unavailable; inspect dependency health even when `/health/ready` returns success. Generation uses a Hangfire job, not public Files endpoints; `/hangfire` remains Admin-only. See [Files and PDF](development/files-and-pdf.md), the [generation runbook](operations/runbooks.md#stuck-or-failed-file-generation) and [deployment checklist](operations/deployment-checklist.md).

<!--#endif-->
## Git conventions and hooks

Husky.Net is a .NET local tool. `dotnet restore` installs hooks unless `CI=true`.

```text
type(scope)?: description
```

Valid types: `build`, `chore`, `ci`, `docs`, `feat`, `fix`, `perf`, `refactor`, `revert`, `style`, `test`. Scopes are optional lowercase alphanumeric with `._-` allowed. `commit-msg` validates this format; `pre-push` runs unit and architecture tests, not Docker-dependent integration tests.

Branches release as follows: `develop` produces alpha releases, `staging` release candidates, and `main` stable releases. Feature branches inherit their increment from `develop` and publish no release.

## CI/CD and GitVersion

CI/CD is owned by the team adopting this template. The repository includes GitHub Actions reference workflows (`ci-pr.yml`, `ci-develop.yml`, `ci-staging.yml`, and `ci-main.yml`) and a reference `Jenkinsfile`; it does not prescribe which provider to use or configure the team's credentials, environments, deployment platform, secret store, approval model, rollback mechanism, or operational integrations.

Choose and adapt one reference before relying on automated validation, releases, or deployments. A cloned repository does not gain team CI/CD merely because these files are present.

GitVersion maps `feat` to minor, `fix`/`refactor`/`perf` to patch, and `feat!` or `BREAKING CHANGE` to major. `chore: skip ci` and `docs: no bump` avoid a release.

The included GitHub Actions branch workflows already use `actions/checkout@v4` with `fetch-depth: 0` for GitVersion. Preserve complete history when adapting any branch-push workflow because a shallow checkout can silently produce `0.1.0`. The included pull-request workflow validates tests and coverage but intentionally has no release step. Keep pull-request validation separate from branch release workflows.

Every CI reference also runs `scripts/check-email-templates.sh` (Node from `tools/email-templates/.nvmrc`, `npm ci`, MJML compile, diff check) so committed email templates cannot drift from their sources; see [email templates](development/email-templates.md). The Jenkins agent needs Node.js and npm for that stage.

Set `CI: "true"` on `dotnet restore` to avoid hook installation. Before integration tests, warm the PostgreSQL and Redis images when the selected CI platform benefits from it: `docker pull postgres:17-alpine && docker pull redis:7-alpine`.

<!--#if (IncludePdf)-->
The GitHub Actions references also pre-pull the pinned Gotenberg image for PDF-enabled integration tests. Keep that version/digest synchronized with Compose, Aspire and `GotenbergContractTests`; those tests verify actual rendering and isolation, not just container startup.

<!--#endif-->
Coverage is observational, not a gate. Unit, architecture, and integration layers use `--collect:"XPlat Code Coverage" --results-directory ./coverage/<layer>`. `reportgenerator` must be in `dotnet-tools.json`, restored with `dotnet tool restore`, and invoked with separate arguments:

```yaml
dotnet tool run reportgenerator -reports:'./coverage/**/coverage.cobertura.xml' -targetdir:./coverage/report -reporttypes:Html
```

Publish `./coverage`, not only `./coverage/report`, so raw coverage survives report-generation failures. If report generation is non-blocking in the selected CI platform, verify its fallback behavior by failing the primary report step; a success-only fallback hides breakage.

The Jenkins reference deliberately leaves registry, credential IDs, deploy commands, and the smoke-test target for the adopting team to configure. The adopting team also owns staging/production environment protection, reviewer approvals, rollout strategy, and rollback automation. After every production deployment, run:

```bash
BASE_URL=https://your-app.example.com ./scripts/smoke-test.sh
```

The smoke test verifies health, registration, login, refresh, logout, token revocation, and anti-enumeration. Extend its designated section for domain endpoints.
