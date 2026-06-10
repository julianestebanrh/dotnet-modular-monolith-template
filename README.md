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

# Uninstall (dev loop)
dotnet new uninstall ModularMonolith.Template
```

## What's included

| Layer | Description |
|-------|-------------|
| `src/Modules/Identity/` | Full ASP.NET Identity auth: Register, Login, Logout, RefreshToken, ForgotPassword, ResetPassword, ConfirmEmail |
| `src/Modules/Notifications/` | Event-driven email via Outbox — stateless, no DbContext |
| `src/Modules/Example/` | Optional reference slice: CQRS, named filters, Mapster, soft delete, fire-and-forget |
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

GitHub Actions workflows (`.github/workflows/`) run on push to each protected branch:

1. Restore → Unit tests → Architecture tests → Integration tests
2. **GitVersion** computes the semantic version from commit history
3. A GitHub Release is created automatically with generated release notes
4. A manual-approval deploy job targets the environment (staging / production)

> **Required**: repositories must have GitHub Environments `staging` and `production` configured in Settings → Environments with required reviewers.

### Smoke test

After deploying, run the generic smoke test against the live environment:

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
