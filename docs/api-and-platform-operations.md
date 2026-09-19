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

## Git conventions and hooks

Husky.Net is a .NET local tool. `dotnet restore` installs hooks unless `CI=true`.

```text
type(scope)?: description
```

Valid types: `build`, `chore`, `ci`, `docs`, `feat`, `fix`, `perf`, `refactor`, `revert`, `style`, `test`. Scopes are optional lowercase alphanumeric with `._-` allowed. `commit-msg` validates this format; `pre-push` runs unit and architecture tests, not Docker-dependent integration tests.

Branches release as follows: `develop` produces alpha releases, `staging` release candidates, and `main` stable releases. Feature branches inherit their increment from `develop` and publish no release.

## CI/CD and GitVersion

GitVersion maps `feat` to minor, `fix`/`refactor`/`perf` to patch, and `feat!` or `BREAKING CHANGE` to major. `chore: skip ci` and `docs: no bump` avoid a release.

Every branch-push workflow that computes GitVersion (`ci-develop.yml`, `ci-staging.yml`, `ci-main.yml`) requires full history:

```yaml
- uses: actions/checkout@v4
  with:
    fetch-depth: 0
```

Without it GitVersion can silently produce `0.1.0`. `ci-pr.yml` validates every pull request, including stacked PRs, but intentionally has no GitVersion or release step and uses read-only contents permission. Do not merge PR validation with branch release workflows.

Every workflow sets `CI: "true"` on `dotnet restore` to avoid hook installation. Workflows warm Docker images before integration tests: `docker pull postgres:17-alpine && docker pull redis:7-alpine`.

Coverage is observational, not a gate. Unit, architecture, and integration layers use `--collect:"XPlat Code Coverage" --results-directory ./coverage/<layer>`. `reportgenerator` must be in `dotnet-tools.json`, restored with `dotnet tool restore`, and invoked with separate arguments:

```yaml
dotnet tool run reportgenerator -reports:'./coverage/**/coverage.cobertura.xml' -targetdir:./coverage/report -reporttypes:Html
```

Keep `continue-on-error: true` for report generation and upload `./coverage`, not `./coverage/report`, so raw coverage survives report failures. When using a fallback after `continue-on-error`, verify it by failing the primary step; a success-only fallback hides breakage.

`deploy-staging` and `deploy-production` target protected GitHub Environments and require configured reviewer approval. After deployment run:

```bash
BASE_URL=https://your-app.example.com ./scripts/smoke-test.sh
```

The smoke test verifies health, registration, login, refresh, logout, token revocation, and anti-enumeration. Extend its designated section for domain endpoints.
