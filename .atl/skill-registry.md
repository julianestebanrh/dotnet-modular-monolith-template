# Skill Registry

**Delegator use only.** Any agent that launches sub-agents reads this registry to resolve compact rules, then injects them directly into sub-agent prompts. Sub-agents do NOT read this registry or individual SKILL.md files.

## Project Context

**Project**: ModularMonolith template — production-ready .NET 10 Modular Monolith  
**Source of truth**: `/Users/julianestebanrh/Documents/Development/Personal/resume-platform`  
**Architecture**: Modular Monolith — single deployable, independent modules, IOutboxContext pattern

### Stack
- Runtime: .NET 10, ASP.NET Core 10
- ORM: EF Core 10 + Npgsql
- Auth: ASP.NET Identity + JWT Bearer (15min access token, DB-backed refresh tokens)
- Cache: StackExchange.Redis (ICacheService — MUST be Singleton)
- Jobs: Hangfire + PostgreSQL storage
- Observability: OpenTelemetry + Serilog
- Mapping: Mapster (ProjectTo for IQueryable, Adapt post-materialization ONLY)
- Feature flags: Microsoft.FeatureManagement
- API docs: Scalar + ASP.NET Core OpenAPI (Microsoft.OpenApi 2.0)
- Dev: .NET Aspire 9.3 OR Docker Compose
- Tests: xUnit + Testcontainers (pg:17-alpine, redis:7-alpine) + NetArchTest
- Versioning: GitVersion (conventional commits → semver)
- Hooks: Husky.Net 0.9.1

### Module Map
| Module | Schema | DbContext base | IOutboxContext |
|--------|--------|---------------|----------------|
| Identity | `identity` | `IdentityDbContext<ApplicationUser>, IOutboxContext` | direct impl |
| Notifications | none | none (stateless) | no |
| Administration | none | none (stateless) | no |
| Example | `example` | `BaseModuleDbContext` | via base |
| Shared/Audit | `shared` | `DbContext` | no |

### Key Files
- `src/Shared/Infrastructure/Outbox/IOutboxContext.cs` — headline pattern
- `src/Shared/Infrastructure/Outbox/BaseModuleDbContext.cs` — audit timestamps via CurrentValue
- `src/Shared/Domain/IAuditable.cs` — read-only interface (no public setters)
- `src/Api/Extensions/BearerSecuritySchemeTransformer.cs` — Microsoft.OpenApi 2.0 compatible
- `tests/ArchitectureTests/` — 35 tests enforcing architecture rules
- `docs/` — architecture, workflow, module-communication, outbox-vs-hangfire, misuse guides
- `CLAUDE.md` — authoritative AI guide (17 sections + gotchas)

---

## User Skills

| Trigger | Skill | Path |
|---------|-------|------|
| Writing C#/.NET code, reviewing, refactoring, DI, async | dotnet-patterns | ~/.claude/skills/dotnet-patterns/SKILL.md |
| Modular Monolith design, module boundaries, inter-module communication, integration events | milan-modular-monolith | /Users/julianestebanrh/Documents/Development/Skills/milan-jovanovic-dotnet/skills/milan-modular-monolith/SKILL.md |
| Vertical Slice Architecture, feature folders, single-file slices, REPR pattern | milan-vertical-slice | /Users/julianestebanrh/Documents/Development/Skills/milan-jovanovic-dotnet/skills/milan-vertical-slice/SKILL.md |
| Outbox Pattern, Inbox deduplication, reliable messaging, dual-write problem | milan-outbox-inbox | /Users/julianestebanrh/Documents/Development/Skills/milan-jovanovic-dotnet/skills/milan-outbox-inbox/SKILL.md |
| ASP.NET Identity, JWT, refresh tokens, authorization policies, ICurrentUser | milan-authentication | /Users/julianestebanrh/Documents/Development/Skills/milan-jovanovic-dotnet/skills/milan-authentication/SKILL.md |
| .NET Aspire AppHost, ServiceDefaults, OpenTelemetry, health checks, service discovery | milan-aspire | /Users/julianestebanrh/Documents/Development/Skills/milan-jovanovic-dotnet/skills/milan-aspire/SKILL.md |
| DDD aggregates, value objects, domain events, bounded contexts, entity modeling | milan-ddd | /Users/julianestebanrh/Documents/Development/Skills/milan-jovanovic-dotnet/skills/milan-ddd/SKILL.md |
| EF Core performance, AsNoTracking, N+1, bulk ops, ExecuteUpdate, compiled queries | milan-ef-core-performance | /Users/julianestebanrh/Documents/Development/Skills/milan-jovanovic-dotnet/skills/milan-ef-core-performance/SKILL.md |
| CQRS commands, queries, handlers, pipeline behaviors, Vertical Slice features | milan-cqrs-mediatr | /Users/julianestebanrh/Documents/Development/Skills/milan-jovanovic-dotnet/skills/milan-cqrs-mediatr/SKILL.md |
| Result pattern, ErrorOr, error handling, ToProblemDetails, railway-oriented | milan-result-pattern | /Users/julianestebanrh/Documents/Development/Skills/milan-jovanovic-dotnet/skills/milan-result-pattern/SKILL.md |
| EF Core DbContext config, IEntityTypeConfiguration, owned types, value converters | milan-ef-core-patterns | /Users/julianestebanrh/Documents/Development/Skills/milan-jovanovic-dotnet/skills/milan-ef-core-patterns/SKILL.md |
| Minimal APIs, IEndpoint pattern, TypedResults, route groups, endpoint filters | milan-minimal-apis | /Users/julianestebanrh/Documents/Development/Skills/milan-jovanovic-dotnet/skills/milan-minimal-apis/SKILL.md |
| Testing strategy, xUnit, Testcontainers, integration tests, WebApplicationFactory | milan-testing-strategy | /Users/julianestebanrh/Documents/Development/Skills/milan-jovanovic-dotnet/skills/milan-testing-strategy/SKILL.md |
| Architecture tests, NetArchTest, dependency rule, module isolation, naming conventions | milan-architecture-tests | /Users/julianestebanrh/Documents/Development/Skills/milan-jovanovic-dotnet/skills/milan-architecture-tests/SKILL.md |
| Creating, opening, or preparing PRs for review | branch-pr | ~/.claude/skills/branch-pr/SKILL.md |
| PRs over 400 lines, stacked PRs, review slices | chained-pr | ~/.claude/skills/chained-pr/SKILL.md |
| Creating GitHub issues, bug reports, feature requests | issue-creation | ~/.claude/skills/issue-creation/SKILL.md |
| Implementation, commit splitting, keeping tests with code | work-unit-commits | ~/.claude/skills/work-unit-commits/SKILL.md |
| judgment day, dual review, adversarial review | judgment-day | ~/.claude/skills/judgment-day/SKILL.md |
| Writing guides, READMEs, RFCs, architecture docs | cognitive-doc-design | ~/.claude/skills/cognitive-doc-design/SKILL.md |
| PR feedback, issue replies, reviews, GitHub comments | comment-writer | ~/.claude/skills/comment-writer/SKILL.md |

---

## Compact Rules

Pre-digested rules per skill. Delegators copy matching blocks into sub-agent prompts as `## Project Standards (auto-resolved)`.

### dotnet-patterns
- Use `records` and `init`-only properties for DTOs and value objects — mutability must be justified
- Always pass `CancellationToken` through the full async call chain — never ignore it
- Use `IReadOnlyList<T>` / `IReadOnlyCollection<T>` for return types; never expose mutable collections
- Depend on interfaces, not concrete types — register via DI with correct lifetime (Scoped for EF repos)
- Never use `.Result` or `.Wait()` — async all the way
- Prefer `sealed` classes unless inheritance is explicitly designed for
- EF Core: no lazy loading — always explicit `.Include()` or projection queries
- Never expose domain entities directly from API — map to DTOs at the boundary

### milan-modular-monolith
- Each module exposes ONLY: event records in `Shared/Contracts` + optional public query interface — never internal domain/application types
- Modules communicate async via Integration Events (preferred) or sync via public interface (for reads only)
- Each module has its OWN DbContext with its OWN PostgreSQL schema
- Never JOIN across module schemas in EF
- Architecture tests MUST prohibit internal module type references from day 1
- **IOutboxContext**: implement on EVERY DbContext that participates in Outbox; register `services.AddScoped<IOutboxContext>(sp => sp.GetRequiredService<XxxModuleDbContext>())`
- **ICacheService**: MUST be Singleton — IdempotencyKeyMiddleware resolves from root scope
- **ICurrentUser**: MUST be Scoped — reads from HttpContext per-request

### milan-vertical-slice
- Each feature: Request (sealed record) + Validator + Handler (internal sealed) + Endpoint in one folder
- `Shared/` inside a module = intra-module only; `Shared/Contracts` = cross-module communication only
- Never put business logic in `Common/` or `Shared/` — only infrastructure abstractions live there
- Single-file slice for simple CRUD; folder-per-feature when handler exceeds ~80 lines
- Commands are `sealed record` — never classes, never mutable
- **Commands MUST NOT have UserId property** — use `ICurrentUser` in handler instead (security rule)

### milan-outbox-inbox
- OutboxMessage written in the SAME EF `SaveChangesAsync` as the domain entity — NEVER after the fact
- Use `ConvertDomainEventsToOutboxMessagesInterceptor` to auto-convert domain events
- Both `ProcessOutboxMessagesJob` and `CleanupOutboxMessagesJob` use `GetServices<IOutboxContext>()` — NOT `GetServices<BaseModuleDbContext>()`
- Max 3 retries then dead-letter; uses `FOR UPDATE SKIP LOCKED` for multi-instance safety
- **NEVER rename a Contracts event type** that might have queued messages — breaks `Type.GetType()` resolution

### milan-authentication
- `ICurrentUser` lives in `Shared/Application/Ports/` — never expose `HttpContext` to handlers
- JWT: 15min expiry, `ClockSkew = TimeSpan.Zero`
- Refresh token rotation: revoke old on use, insert new — atomically
- Identity lockout: `MaxFailedAccessAttempts = 5`, always return "Invalid credentials" (no enumeration)
- SecretKey NEVER in `appsettings.json` — User Secrets (dev), env var `JwtSettings__Secret` (prod)
- Rate limit `/api/v1/auth/*` — lower limit than general endpoints

### milan-ddd
- Aggregate root is ONLY entry point — no public setters (architecture test enforces this)
- Value objects: `sealed record` with `.New()` and `.From()` factories — NEVER plain classes (architecture test)
- Domain events: `sealed record` implementing `IDomainEvent` — NEVER plain classes (architecture test)
- `IAuditable`: read-only interface (`{ get; }`) — infra sets via `entry.Property(nameof(...)).CurrentValue`
- Domain events raised INSIDE aggregate methods, collected via `_domainEvents`

### milan-ef-core-performance
- `AsNoTracking()` on ALL query handlers — tracking only for writes
- `.ProjectTo<TDto>()` (Mapster) for IQueryable projections — SQL-translated
- `.Adapt<TDto>()` ONLY post-materialization — NEVER on IQueryable (loads all columns)
- **Named query filters**: `HasQueryFilter("UserIsolation", ...)` and `HasQueryFilter("SoftDelete", ...)` — named, independently bypassable via `IgnoreQueryFilters(["FilterName"])`
- `IgnoreQueryFilters(["FilterName"])` bypasses ALL named filters matching that name — compensate with manual `.Where()` for other filters

### milan-cqrs-mediatr
- Commands: `sealed record`, handlers: `internal sealed class`
- Commands change state, queries return data — NEVER both (architecture test: `NoType_ShouldImplementBothICommandAndIQuery`)
- Handlers return `ErrorOr<TResult>` — no exceptions for business failures
- **Handlers MUST NOT inject other handlers** (architecture test: `Handlers_ShouldNotInjectOtherHandlers`)
- **Validators MUST NOT inject repos or services** (architecture test: `Validators_ShouldOnlyValidateInputFormat`)

### milan-minimal-apis
- Each endpoint: `sealed class XxxEndpoint : IEndpoint`
- `TypedResults` not `Results` — compile-time type safety
- **Endpoints MUST NOT inject DbContext** (architecture test: `Endpoints_ShouldNotInjectDbContext`)
- **Endpoints MUST NOT inject repos or domain services** (architecture test: `Endpoints_ShouldNotInjectRepositoriesOrDomainServices`)

### milan-testing-strategy
- NEVER use SQLite in-memory — behavior differs from PostgreSQL
- Integration tests: `WebApplicationFactory<Program>` + Testcontainers (pg:17-alpine, redis:7-alpine)
- Shared fixture via `[CollectionDefinition("Integration")]`
- **No DB reset** between tests — use unique email per test (`$"test_{Guid.NewGuid():N}@example.com"`)
- **Polling for async assertions**: `PollHelper.WaitUntilAsync(condition, timeout: 5s, interval: 100ms)`
- Admin token: `IJwtService.GenerateAccessToken(Guid.NewGuid(), "admin@test.com", ["items:manage"])`
- Replace `IEmailSender` with `FakeEmailSender` in `ConfigureTestServices`

### milan-architecture-tests
- Module internal types MUST NOT be referenced from other modules
- All command/query handler implementations MUST be `internal sealed class`
- Domain MUST NOT depend on Application, Infrastructure, or EF Core
- Every `IOutboxContext` implementation must be registered in DI (`OutboxCompletenessTests`)
- Run architecture tests in CI on every push — failing these blocks merge

### branch-pr
- Every PR MUST link an approved issue (`Closes #N`)
- Branch naming: `type/description` — e.g. `feat/email-confirmation`, `fix/cursor-pagination`
- Conventional commit types: `feat | fix | refactor | perf | test | docs | chore | ci | build | revert | style`

### work-unit-commits
- Each commit = one coherent change reviewable on its own
- Keep test and implementation in the same commit
- Use conventional commits (enforced by Husky pre-commit hook)
- Never commit broken state — every commit must build and pass tests

---

## Project Conventions

| File | Path | Notes |
|------|------|-------|
| AI developer guide | CLAUDE.md | 17 sections + gotchas. Authoritative for AI agents. |
| Architecture overview | docs/architecture.md | Stack, layers, data flows |
| Developer workflow | docs/workflow.md | Setup, feature dev, module creation |
| Module communication | docs/module-communication.md | Outbox vs interface, examples |
| Outbox vs Hangfire | docs/outbox-vs-hangfire.md | Decision guide with examples |
| Architecture misuse | docs/architecture-misuse.md | What NOT to do and why |
| Git workflow | CLAUDE.md §15 | Conventional commits, branch strategy |
| CI/CD | CLAUDE.md §16 | GitVersion, GitHub Actions, fetch-depth gotcha |
| Docker alternative | CLAUDE.md §17 | docker-compose.yml, appsettings.Docker.json |
