# ModularMonolith

A production-ready .NET 10 modular monolith built from the `modular-monolith` template.

## Quick Start

### Install the template

```bash
# From NuGet (once published)
dotnet new install ModularMonolith.Template

# Or directly from the repo (no NuGet publish needed)
git clone https://github.com/julianestebanrh/dotnet-modular-monolith-template.git
dotnet new install ./dotnet-modular-monolith-template

# Or from the repo root during dev
dotnet new install .
```

### Generate a new project

```bash
# Default (includes Example module)
dotnet new modular-monolith -n MyProject

# Without Example module
dotnet new modular-monolith -n MyProject --ExampleModule false

# With Saga/Process Manager infrastructure (advanced, opt-in, requires --ExampleModule true)
dotnet new modular-monolith -n MyProject --Saga true

# Uninstall (dev loop)
dotnet new uninstall ModularMonolith.Template
```

## What's included

| Layer | Description |
|-------|-------------|
| `src/Modules/Identity/` | Full ASP.NET Identity auth: Register, Login, Logout, RefreshToken, ForgotPassword, ResetPassword, ConfirmEmail |
| `src/Modules/Notifications/` | Event-driven email via Outbox — stateless, no DbContext |
| `src/Modules/Example/` | Optional reference slice: CQRS, named filters, Mapster, soft delete, fire-and-forget |
| Saga/Process Manager infra | Opt-in via `--Saga true` (default `false`); Item Publication demo with compensation/timeouts. Advanced — depends on `--ExampleModule true` |
| `src/Shared/Domain/` | Entity<TId>, IDomainEvent, IAuditable, IUserOwned |
| `src/Shared/Application/` | ICommand/IQuery, decorator pipeline (Logging/Validation/Audit), ICacheService, pagination |
| `src/Shared/Infrastructure/` | IOutboxContext, BaseModuleDbContext, ProcessOutboxMessagesJob, Redis cache, Audit |
| `src/Shared/Contracts/` | Cross-module event records |
| `src/ServiceDefaults/` | OTel traces/metrics/logs, health checks, resilience |
| `src/AppHost/` | Aspire 9.3 orchestration: Postgres + pgAdmin, Redis + Commander |
| `tests/` | Unit, Integration (Testcontainers), Architecture (NetArchTest) |

## Prerequisites

| Tool | Version | Notes |
|------|---------|-------|
| .NET SDK | 10.0+ | `dotnet --version` must show 10.x |
| Docker Desktop | latest | Required for Testcontainers + infrastructure |
| Aspire workload | 9.x | `dotnet workload install aspire` (optional, see Docker alternative) |

## Developer setup

### Option A — with Aspire (recommended)

1. Install the Aspire workload (one-time):
   ```bash
   dotnet workload install aspire
   ```
2. Set JWT signing key:
   ```bash
   dotnet user-secrets set "JwtSettings:Secret" "your-secret-min-32-chars" --project src/Api
   ```
3. Run:
   ```bash
   dotnet run --project src/AppHost
   ```
4. Open the Aspire dashboard at `https://localhost:15888`

### Option B — with Docker Compose (no Aspire workload needed)

1. Start infrastructure:
   ```bash
   docker compose up -d
   ```
2. Set JWT signing key and run:
   ```bash
   dotnet user-secrets set "JwtSettings:Secret" "your-secret-min-32-chars" --project src/Api
   dotnet run --project src/Api --launch-profile docker
   ```

| Service | URL |
|---------|-----|
| API | http://localhost:5000 |
| Scalar (OpenAPI) | http://localhost:5000/scalar/v1 |
| pgAdmin | http://localhost:5050 (admin@local.dev / admin) |
| RedisCommander | http://localhost:8081 |

### Option C — full stack in Docker

```bash
JWT_SECRET="your-secret-min-32-chars" docker compose -f docker-compose.full.yml up --build
```

## Running tests

```bash
dotnet test                                    # all tests (requires Docker for integration)
dotnet test tests/UnitTests/                  # unit tests only
dotnet test tests/ArchitectureTests/          # architecture rules only
dotnet test tests/IntegrationTests/           # requires Docker running
```

## Git workflow

This project enforces [Conventional Commits](https://www.conventionalcommits.org) via **Husky.Net** (a .NET tool — no Node.js required). Hooks are installed automatically on `dotnet restore`.

### Commit types

| Type | Version bump | Example |
|------|-------------|---------|
| `feat:` | minor | `feat(auth): add email confirmation` |
| `fix:` | patch | `fix(outbox): retry after transient failure` |
| `feat!:` or `BREAKING CHANGE` | major | `feat!: remove legacy login endpoint` |
| `chore:`, `docs:`, etc. | patch | `chore: update dependencies` |
| `chore: skip ci` or `docs: no bump` | none | skips release entirely |

### Branch strategy

| Branch | Release type | Tag example |
|--------|-------------|-------------|
| `main` | Stable | `v1.2.0` |
| `staging` | Release Candidate | `v1.2.0-rc.3` |
| `develop` | Alpha | `v1.3.0-alpha.7` |
| `feature/*` | No release | — |

## CI/CD

Two ready-to-use pipeline options are included. Pick one — or use both side by side.

### GitHub Actions (default)

Workflows in `.github/workflows/` run on push to each protected branch:

1. Restore → Unit tests → Architecture tests → Integration tests
2. **GitVersion** computes the semantic version from commit history
3. A GitHub Release is created automatically with generated release notes
4. A manual-approval deploy job targets the environment (staging / production)

> **Required**: create GitHub Environments `staging` and `production` in Settings → Environments and add required reviewers.

### Jenkins

A declarative `Jenkinsfile` is included in the repo root for teams using Jenkins. It mirrors the GitHub Actions flow with the same 4-step test suite plus Docker image build and deploy placeholders.

#### Agent prerequisites

The Jenkins agent must have the following tools on `PATH`:

| Tool | Version | Notes |
|------|---------|-------|
| .NET SDK | 10.x | `dotnet` CLI |
| Docker | any recent | daemon must be accessible — required by Testcontainers |
| Git | 2.x+ | — |
| `dotnet-gitversion` | 6.x | **optional** — pipeline falls back to `git describe` if absent |

> **Testcontainers**: integration tests spin up Postgres and Redis containers. The agent must either run on a host with Docker or have the host socket mounted (`-v /var/run/docker.sock:/var/run/docker.sock`).

#### Setup steps

**1. Configure pipeline parameters** (first run in Jenkins UI or via seed job):

| Parameter | Default | Description |
|-----------|---------|-------------|
| `DOCKER_REGISTRY` | _(empty)_ | Registry host, e.g. `ghcr.io/your-org` |
| `IMAGE_NAME` | `modular-monolith` | Image name inside the registry |
| `RUN_INTEGRATION_TESTS` | `true` | Set `false` if the agent has no Docker daemon |
| `DEPLOY_URL` | _(empty)_ | Live URL for the smoke test after deploy |

**2. Add credentials** to the Jenkins Credentials Store before wiring the push/deploy stages:

| Credential ID | Type | Used for |
|---------------|------|----------|
| `DOCKER_REGISTRY_CREDS` | Username + Password | `docker login` to your registry |
| `KUBECONFIG_ID` | Secret File | kubectl deploy (Option A) |
| `FLY_API_TOKEN` | Secret Text | fly.io deploy (Option B) |
| `DEPLOY_SSH_KEY` | SSH Private Key | SSH + docker compose deploy (Option C) |

Add only the credentials for the deploy option your team will use.

**3. Uncomment the Push stage** (`Jenkinsfile` line ~194) and replace `DOCKER_REGISTRY_CREDS` with your credential ID.

**4. Uncomment one deploy pattern** in the Deploy stage (~line 237) — three options are provided:
- **Option A** — `kubectl set image` for Kubernetes
- **Option B** — `fly deploy` for fly.io
- **Option C** — SSH + `docker compose up -d` for a plain VPS

**5. Set `DEPLOY_URL`** to the live environment URL so the smoke test runs after deploy.

**6. (Optional) Wire failure notifications** in `post { failure { } }` — a Slack example is commented out.

#### How versioning works

GitVersion reads the full commit history and branch name to compute the semver:

| Branch | Version format | Example |
|--------|---------------|---------|
| `main` | `1.2.0` | stable release |
| `staging` | `1.2.0-rc.3` | release candidate |
| `develop` | `1.3.0-alpha.7` | pre-release |

> **Critical**: the Jenkinsfile forces a full-history clone (`CloneOption(shallow: false, depth: 0)`). Never override this — a shallow clone causes GitVersion to silently produce `0.1.0` on every commit.

### Smoke test

After deploying, the pipeline runs the smoke test automatically if `DEPLOY_URL` is set. You can also run it manually:

```bash
BASE_URL=https://your-app.example.com ./scripts/smoke-test.sh
```

Extend `scripts/smoke-test.sh` with your domain-specific endpoints.

## Documentation

| Document | Description |
|----------|-------------|
| [`docs/architecture.md`](docs/architecture.md) | Architecture overview — layers, module responsibilities, data flows, tech stack |
| [`docs/workflow.md`](docs/workflow.md) | Developer workflow — setup, adding features, adding modules, releasing |
| [`docs/module-communication.md`](docs/module-communication.md) | How modules communicate — Outbox vs sync interfaces, examples, forbidden patterns |
| [`docs/outbox-vs-hangfire.md`](docs/outbox-vs-hangfire.md) | Decision guide — when to use Outbox, Hangfire, or both |
| [`docs/architecture-misuse.md`](docs/architecture-misuse.md) | What NOT to do — 12 anti-patterns with explanations and the tests that catch them |
| [`CLAUDE.md`](CLAUDE.md) | AI developer guide — patterns, gotchas, EF rules, CPM, git workflow, CI/CD |
