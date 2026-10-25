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

The Docker profile uses `ASPNETCORE_ENVIRONMENT=Docker` and `appsettings.Docker.json` for localhost database and Redis endpoints. For the complete stack:

```bash
JWT_SECRET="your-secret" docker compose -f docker-compose.full.yml up --build
```

The Dockerfile uses SDK-to-runtime multi-stage builds, a non-root user, and project-file-first copy order for restore-layer caching.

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
