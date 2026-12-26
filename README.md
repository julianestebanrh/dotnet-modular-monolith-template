# ModularMonolith

A production-ready .NET 10 modular monolith built from the `modular-monolith` template.

Start locally with Aspire or Docker Compose, then use the reference automation only after adapting it to your team's platform. The diagrams below are intentionally compact; see the [architecture overview](docs/architecture/overview.md) for the complete module, request, Outbox, sync-read, and database flows.

## Start here

1. Install the template and generate a project.
2. Choose Aspire or Docker Compose for local development.
3. Run the relevant tests before changing the template.

## Install the template

```bash
# From NuGet (once published)
dotnet new install ModularMonolith.Template

# Or directly from the repo (no NuGet publish needed)
git clone https://github.com/julianestebanrh/dotnet-modular-monolith-template.git
dotnet new install ./dotnet-modular-monolith-template

# Or from the repo root during dev
dotnet new install .
```

## Generate a new project

```bash
# Default (includes Example module)
dotnet new modular-monolith -n MyProject

# Without Example module
dotnet new modular-monolith -n MyProject --ExampleModule false

# Uninstall (dev loop)
dotnet new uninstall ModularMonolith.Template
```

<!--#if (IncludePdf)-->
### Optional Files and PDF support

Only available when the project is generated with `--include-pdf`.

```bash
dotnet new modular-monolith -n MyProject --include-pdf true
```

The flag defaults to false. It adds the Files module, owner-defined PDF templates/model providers, durable Outbox-to-Hangfire generation, owner-authorized file reads, and internal Gotenberg infrastructure and tests. It is independent of `--ExampleModule`. Configure `Storage:Provider` and `Pdf:Gotenberg:BaseUrl` before startup; Development supplies Local storage and Aspire supplies the rendering endpoint. See [Files and PDF](docs/development/files-and-pdf.md) for integration, limits and security.

<!--#endif-->
<!--#if (SampleEnabled)-->
### Optional Certificates owner sample

```bash
dotnet new modular-monolith -n MyProject --include-pdf true --include-sample true
```

`--include-sample` defaults to false and is ignored without `--include-pdf`. It adds a user-owned Certificates module demonstrating the full Outbox → Files PDF pipeline → owner completion → Notifications attachment/link workflow. All status/download endpoints require the authenticated owner; email links do not bypass login. It is independent of `--ExampleModule`. See the [Certificates guide](docs/development/samples-certificates.md) for the sequence, endpoints, copying patterns and removal steps.

<!--#endif-->
## At a glance

### System map

```mermaid
flowchart TB
    Client[Client] --> Api[API host]
    subgraph Modules[Modules]
        Identity[Identity]
        Administration[Administration]
        Notifications[Notifications]
        Example[Example optional]
    end
    Api --> Modules
    Modules --> Shared[Shared domain, application, contracts, infrastructure]
    Modules --> Postgres[(PostgreSQL schemas)]
    Shared --> Redis[(Redis)]
```

### A write reaches an event handler

```mermaid
flowchart LR
    Request[Write request] --> Endpoint[Endpoint]
    Endpoint --> Handler[Command handler]
    Handler --> Transaction[Module data and Outbox message]
    Transaction --> Job[Outbox job]
    Job --> Inbox[Inbox deduplication]
    Inbox --> Consumer[Event handler]
```

### Local and deployment path

```mermaid
flowchart LR
    Developer[Developer] --> Local[Aspire or Docker Compose]
    Local --> Api[Local API host]
    Source[Source repository] --> Reference[GitHub Actions or Jenkins reference pipeline]
    Reference --> Configure[Adopter configuration]
    Configure --> Environment[Team-owned deployment environment]
```

These diagrams introduce the shape of the template, not every implementation detail. Read the [architecture overview](docs/architecture/overview.md) before changing module communication or persistence.

## What's included

| Layer | Description |
|-------|-------------|
| `src/Modules/Identity/` | Full ASP.NET Identity auth: Register, Login, Logout, RefreshToken, ForgotPassword, ResetPassword, ConfirmEmail, ResendConfirmation — with account-partitioned auth rate limiting, JTI-based access-token revocation at logout, ownership-checked refresh-token revocation, and anti-enumeration guards on every public endpoint |
| `src/Modules/Notifications/` | Event-driven email via Outbox — stateless, no DbContext. HTML + plain-text emails from Liquid templates compiled from MJML (`tools/email-templates/`) |
| `src/Modules/Example/` | Optional reference slice: CQRS, named filters, Mapster, soft delete, fire-and-forget |
<!--#if (IncludePdf)-->
| `src/Modules/Files/` | Optional PDF generation and metadata: owner-defined templates, reference-only events, Hangfire jobs, authorized reads through `IFileAccess`; no public download endpoint |
<!--#endif-->
<!--#if (SampleEnabled)-->
| `src/Modules/Certificates/` | Optional owner sample (`--include-pdf true --include-sample true`): user-owned certificate, durable PDF request/completion, authorized download and document email |
<!--#endif-->
| `src/Shared/Domain/` | Entity<TId>, IDomainEvent, IAuditable, IUserOwned |
| `src/Shared/Application/` | ICommand/IQuery, decorator pipeline (Logging/Validation/Audit), ICacheService, pagination |
| `src/Shared/Infrastructure/` | IOutboxContext, BaseModuleDbContext, ProcessOutboxMessagesJob, Redis cache, Audit, Liquid template renderer, `IFileStorage` (Local and S3-compatible) |
| `src/Shared/Contracts/` | Cross-module event records |
| `src/ServiceDefaults/` | OTel traces/metrics/logs, health checks, resilience |
| `src/AppHost/` | Aspire 17 orchestration: Postgres + pgAdmin, Redis + Commander, Mailpit (dev mail catcher), SeaweedFS (dev S3 storage) |
| `tools/email-templates/` | MJML build tooling for email templates (Node only needed when editing templates) |
| `tests/` | Unit, Integration (Testcontainers), Architecture (NetArchTest) |

## Prerequisites

| Tool | Version | Notes |
|------|---------|-------|
| .NET SDK | 10.0+ | `dotnet --version` must show 10.x |
| Docker Desktop | latest | Required for Testcontainers + infrastructure |
| Aspire workload | 9.x | `dotnet workload install aspire` (optional, see Docker alternative) |
| Node.js | see `tools/email-templates/.nvmrc` | Optional — only to edit MJML email templates and run `scripts/check-email-templates.sh` |
<!--#if (IncludePdf)-->
| Gotenberg | 8.38.1-chromium, digest-pinned | Required with `--include-pdf`; started by Compose/Aspire, internal only. Also configure storage; no Node/browser installation in the API is needed. |
<!--#endif-->

## Local development

### Aspire (recommended)

1. Set the JWT signing key and the public base URL (the API refuses to start without them):
   ```bash
   dotnet user-secrets set "JwtSettings:Secret" "your-secret-min-32-chars" --project src/Api
   dotnet user-secrets set "AppSettings:BaseUrl" "http://localhost:5000" --project src/Api
   ```
2. Run (no Aspire workload is needed with Aspire 17; the first run creates an ignored `src/AppHost/aspire.config.json`):
   ```bash
   dotnet run --project src/AppHost
   ```
3. Open the Aspire dashboard with the login link printed in the console.

On macOS, AirPlay Receiver answers on port 5000 for `localhost` (IPv6) with `403`; call the API at `http://127.0.0.1:5000` or turn AirPlay Receiver off.

### Docker Compose (no Aspire workload needed)

1. Start infrastructure:
   ```bash
   docker compose up -d
   ```
2. Set the JWT signing key and the public base URL, then run:
   ```bash
   dotnet user-secrets set "JwtSettings:Secret" "your-secret-min-32-chars" --project src/Api
   dotnet user-secrets set "AppSettings:BaseUrl" "http://localhost:5000" --project src/Api
   dotnet run --project src/Api --launch-profile docker
   ```

| Service | URL |
|---------|-----|
| API | http://localhost:5000 |
| Scalar (OpenAPI) | http://localhost:5000/scalar/v1 |
| pgAdmin | http://localhost:5050 (admin@local.dev / admin) |
| RedisCommander | http://localhost:8081 |
| Mailpit (dev inbox, SMTP `localhost:1025`) | http://localhost:8025 |
| SeaweedFS (dev S3 API, see [file storage](docs/development/file-storage.md)) | http://localhost:8333 |
<!--#if (IncludePdf)-->
| Gotenberg (internal-only Compose port; `--include-pdf`) | http://127.0.0.1:3000/health |
<!--#endif-->

<!--#if (IncludePdf)-->
With Files enabled, the Docker launch profile requires explicit storage configuration (for example `Storage__Provider=Local` and `Storage__Local__RootPath=artifacts/storage`); unlike Development, it supplies neither a provider nor a Local root. Compose binds Gotenberg to loopback only. Aspire assigns its own host port and injects the URL. Keep it internal in every deployment; see [configuration and startup](docs/development/files-and-pdf.md#configuration-and-startup).

<!--#endif-->
### Full stack in Docker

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

This project enforces [Conventional Commits](https://www.conventionalcommits.org) via **Husky.Net** (a .NET tool — no Node.js required for commits or builds). Hooks are installed automatically on `dotnet restore`. Commits and pushes also require [gitleaks](https://github.com/gitleaks/gitleaks#installing) for the [secret check](docs/operations/security-automation.md#secret-and-sensitive-file-check).

### Commit types

| Type | Version bump | Example |
|------|-------------|---------|
| `feat:` | minor | `feat(auth): add email confirmation` |
| `fix:` | patch | `fix(outbox): retry after transient failure` |
| `feat!:` or `BREAKING CHANGE` | major | `feat!: remove legacy login endpoint` |
| `chore:`, `docs:`, etc. | patch | `chore: update dependencies` |
| `chore: skip ci` or `docs: no bump` | none | skips release entirely |

### Reference branch strategy

| Branch | Reference release type | Tag example |
|--------|-------------|-------------|
| `main` | Stable | `v1.2.0` |
| `staging` | Release Candidate | `v1.2.0-rc.3` |
| `develop` | Alpha | `v1.3.0-alpha.7` |
| `feature/*` | No release | — |

## CI/CD

The repository includes two **reference** pipeline options:

| Reference asset | What it provides |
|---|---|
| [GitHub Actions workflows](.github/workflows/) | Pull-request validation plus branch workflows for tests, coverage, GitVersion, and releases. |
| [`Jenkinsfile`](Jenkinsfile) | A declarative pipeline with test stages and explicit placeholders for registry, credentials, deployment, and smoke testing. |

They are not managed infrastructure and are not enabled for every clone. The adopting team chooses a provider and owns its credentials, environments, approvals, secret store, deployment topology, rollback mechanism, and operational integrations. Adapt and enable one of these references before relying on automated CI or releases.

For pipeline behavior, GitVersion requirements, coverage, smoke tests, and adoption responsibilities, see [API and platform operations](docs/api-and-platform-operations.md).

## Documentation

Start with the [documentation map](docs/README.md) for the full, navigable guide hierarchy.

| Document | Audience and purpose |
|----------|----------------------|
| [`FEATURES.md`](FEATURES.md) | Product-oriented overview of what the template includes. |
| [`CONTRIBUTING.md`](CONTRIBUTING.md) | Contributor reading path, verification, and Definition of Done. |
| [`AGENTS.md`](AGENTS.md) | Canonical portable technical contract for repository work. |
| [`CLAUDE.md`](CLAUDE.md) | Claude compatibility adapter that imports `AGENTS.md`. |
| [`docs/README.md`](docs/README.md) | Complete guide map: architecture, development, operations, AI collaboration, and decisions. |

## License

Released under the [MIT License](LICENSE).
