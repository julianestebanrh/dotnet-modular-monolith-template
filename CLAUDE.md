# ModularMonolith — Developer Guide

This file is the authoritative reference for patterns, gotchas, and conventions in this codebase.
It ships with the generated project so every team member has it.

---

## 1. IOutboxContext Pattern (THE headline pattern)

**Rule**: Outbox participation is defined by an INTERFACE, not a base class.

```csharp
public interface IOutboxContext
{
    DbSet<OutboxMessage> OutboxMessages { get; }
    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}
```

**Why this matters**: C# has no multiple inheritance. Identity must extend `IdentityDbContext`, so it CANNOT also extend `BaseModuleDbContext`. The interface is the universal seam.

- Ordinary modules: extend `BaseModuleDbContext : DbContext, IOutboxContext`
- Identity module: extend `IdentityDbContext<...>, IOutboxContext` directly
- Register EACH context as `IOutboxContext` in DI:
  ```csharp
  services.AddScoped<IOutboxContext>(sp => sp.GetRequiredService<YourModuleDbContext>());
  ```

**Both jobs resolve via interface ONLY:**
```csharp
// CORRECT
var contexts = scope.ServiceProvider.GetServices<IOutboxContext>();

// WRONG — breaks when a context cannot extend BaseModuleDbContext
var contexts = scope.ServiceProvider.GetServices<BaseModuleDbContext>();
```

Adding a new module? Implement `IOutboxContext`, register it in DI. The jobs pick it up automatically.

---

## 2. Module Boundary Rules

- Each module has its OWN `DbContext` with its OWN PostgreSQL schema
- **NEVER** JOIN across module schemas via EF — use cross-module events through the Outbox
- **NEVER** reference another module's assembly — only `Shared/Contracts` and `Shared/Application` ports are allowed
- The only way to call across modules is:
  1. Raise a domain event inside the aggregate
  2. The interceptor serializes it to an `OutboxMessage` in the same transaction
  3. `ProcessOutboxMessagesJob` dispatches it to the consuming module's `IEventHandler<T>`

Architecture tests assert this. Violations fail CI.

---

## 3. EF Core Patterns and Gotchas

### Named Query Filters

Use named filters so they can be bypassed independently:

```csharp
entity.HasQueryFilter("UserIsolation", i => i.UserId == _currentUser.UserId);
entity.HasQueryFilter("SoftDelete", i => i.DeletedAt == null);
```

Bypass a specific filter (keeps others active):
```csharp
dbContext.Items.IgnoreQueryFilters(["UserIsolation"]).ToListAsync();
```

**Gotcha**: `IgnoreQueryFilters()` with NO arguments bypasses ALL filters. Use the named overload to be surgical.

### One Configuration Per Entity

Every entity has exactly one `IEntityTypeConfiguration<T>` in the Infrastructure layer. No data annotations in Domain. Fluent API only.

### Private Parameterless Constructor

EF Core needs this for materialization. Always add one when using factory methods:
```csharp
public sealed class Item : Entity<ItemId>
{
    private Item() { } // For EF Core
    public static Item Create(...) => new Item { ... };
}
```

### Always Explicit Includes

No lazy loading. Always use explicit `.Include()` or project to a DTO.

### AsNoTracking for Reads

Query handlers that don't modify data should use `.AsNoTracking()` to avoid change-tracker overhead.

### Enums as Strings

```csharp
builder.Property(x => x.Status).HasConversion<string>();
```

---

## 4. Outbox Pattern — Operational Notes

- `ProcessOutboxMessagesJob` runs every 10 seconds (cron: `*/10 * * * * *`)
- `CleanupOutboxMessagesJob` runs weekly — deletes processed rows older than 7 days
- Max 3 retries per message; after the 3rd failure the message is dead-lettered (marked processed with error)
- Uses `FOR UPDATE SKIP LOCKED` for multi-instance safety — safe to run multiple instances
- Messages are processed in FIFO order per context (ordered by `OccurredOnUtc`)

**Identity → Notifications flow:**
1. Register/ForgotPassword handler raises a Contracts event
2. Interceptor writes it to `OutboxMessage` in the same EF transaction
3. Job deserializes and dispatches to `IEventHandler<T>` in Notifications
4. Notifications calls `IEmailSender.SendAsync`

Identity NEVER calls `IEmailSender` directly. Architecture tests assert this.

---

## 5. Notifications Module Pattern

- `IEmailSender` lives in `Notifications/Application/` — it is MODULE-OWNED, NOT in Shared
- Only the Notifications module calls `IEmailSender`; no other module may inject it
- To add a new notification: create a Contracts event, raise it from the source module's handler, add an `IEventHandler<TEvent>` in Notifications
- `SmtpEmailSender` uses **MailKit** (`MailKit.Net.Smtp.SmtpClient`), NOT `System.Net.Mail.SmtpClient`. MailKit supports STARTTLS, OAuth2, and async natively. Never replace it with `System.Net.Mail` — it lacks STARTTLS support on modern mail servers.

---

## 6. Testing Rules

### Testcontainers Setup

`IntegrationTestFixture` starts containers ONCE per collection:
- `postgres:17-alpine` — real Postgres, runs migrations on start
- `redis:7-alpine` — real Redis
- `WebApplicationFactory<Program>` — full app in-process

### Async Assertions — Always Poll

Don't assert Outbox effects synchronously. Use the polling helper:

```csharp
await PollUntil(
    () => fakeEmailSender.GetEmailsFor(email).Count > 0,
    timeout: TimeSpan.FromSeconds(5),
    interval: TimeSpan.FromMilliseconds(100));
```

### Fake Services

- `FakeEmailSender` — captures `SendAsync(to, subject, body)` in memory; use `GetEmailsFor(address)` to assert
- `FakeFeatureManager` — per-test flag toggles; inject in `ConfigureTestServices`

### Admin JWT

Use `AdminTokenHelper` to generate a Bearer token directly from `IJwtService`. Don't go through Login in setup — reserve Login for the auth flow tests.

### Data Isolation (NO DB RESET)

There is NO database reset between tests. Each test uses UNIQUE email addresses and UserIds. The UserIsolation query filter partitions data naturally — user A never sees user B's data.

---

## 7. Security Rules

### JWT Signing Key

- **NEVER** put the signing key in `appsettings.json`
- Dev: `dotnet user-secrets set "JwtSettings__Secret" "your-key" --project src/Api`
- Prod: environment variable `JwtSettings__Secret`
- `ClockSkew = TimeSpan.Zero` — no tolerance for clock drift
- Validated at startup (`ValidateOnStart`): Secret ≥ 32 bytes, Issuer/Audience present, lifetimes positive — the app refuses to boot misconfigured
- Token lifetimes: `JwtSettings:AccessTokenMinutes` (default 15) and `JwtSettings:RefreshTokenDays` (default 7). `RefreshToken.Create` receives the lifetime from config — never hardcode it

### Anti-Enumeration

- `ForgotPassword` always returns 204, regardless of whether the email exists
- `Login` always returns "Invalid credentials", never distinguishes between wrong password, unconfirmed email, or locked account

### Refresh Token Rotation

- Every successful `/identity/refresh` call: revoke old row, insert new row, issue new JWT — atomically
- Every `/identity/logout` call: revoke the refresh token row immediately
- Refresh tokens stored in DB (not Redis): durable, auditable, revocable
- Tokens are stored as **SHA-256 hashes** (`RefreshToken.HashToken`) — the raw value is returned once to the client and never persisted. A leaked DB cannot be replayed against the API.
- **Reuse detection**: presenting a revoked/expired refresh token revokes ALL of the user's active tokens (theft signal — the whole stolen chain dies)

### No Hardcoded Secrets

`appsettings.json` contains ONLY placeholder/empty values for sensitive settings. Connection strings are injected by Aspire. See `dotnet user-secrets` workflow above.

---

## 8. Central Package Management (CPM) — CLAUDE Rule

This project uses CPM via `Directory.Packages.props`.

**Rule**: `Directory.Build.props` = BUILD PROPERTIES ONLY (TFM, Nullable, warnings).
**Rule**: `Directory.Packages.props` = ALL NuGet versions.
**Rule**: Individual `.csproj` files use `<PackageReference Include="..." />` with NO `Version=` attribute.

To add a new package:
1. Add `<PackageVersion Include="Package.Name" Version="x.y.z" />` to `Directory.Packages.props`
2. Add `<PackageReference Include="Package.Name" />` to the `.csproj` (no version)
3. DO NOT add `Version=` to the `.csproj`

**Pinned CVE fix**: `Newtonsoft.Json 13.0.4` is pinned to mitigate CVE GHSA-5crp-9r3c-p9vr (remote code execution in older versions). Do not downgrade.

**Pinned beta**: `OpenTelemetry.Instrumentation.EntityFrameworkCore 1.15.1-beta.1` is the only release compatible with EF 10 as of this template version. Monitor for stable release.

---

## 9. Mapster Mapping Rules

### Two patterns — never mix them up

**Query projections** (IQueryable → DTO): use `.ProjectTo<TDto>()` BEFORE `.ToListAsync()`:
```csharp
// CORRECT — translates to SQL, only selected columns fetched
var items = await dbContext.Items
    .AsNoTracking()
    .ProjectTo<ItemSummaryDto>(TypeAdapterConfig.GlobalSettings)
    .ToListAsync(ct);
```

**Post-materialization** (already-loaded entity → DTO): use `.Adapt<TDto>()` AFTER materialization:
```csharp
// CORRECT — entity already in memory
var entity = await dbContext.Items.FindAsync(id, ct);
return entity.Adapt<CreateItemResponse>();
```

**FORBIDDEN**: `.Adapt<T>()` on an unmaterialized `IQueryable`:
```csharp
// WRONG — pulls ALL columns into memory, defeats SQL projection
var items = dbContext.Items.Adapt<List<ItemSummaryDto>>();
```

### Registration

Each module scans its assembly for `IRegister` implementations:
```csharp
TypeAdapterConfig.GlobalSettings.Scan(AssemblyReference.Assembly);
services.AddMapster(); // DI integration
```

---

## 10. EF Migrations

Each module owns its own migration history:
- Identity: `src/Modules/Identity/Infrastructure/Persistence/Migrations/`
- Example: `src/Modules/Example/Infrastructure/Persistence/Migrations/`

Add a migration:
```bash
dotnet ef migrations add <Name> --project src/Modules/Identity --startup-project src/Api --context IdentityModuleDbContext
```

Migrations run on startup (`MigrateAsync()` in `Program.cs`). In tests, the fixture runs them against the container database.

---

## 11. Aspire Resources

- Postgres: connected via `ConnectionStrings__appdb` (injected by Aspire, never hardcoded)
- Redis: connected via `ConnectionStrings__redis` (injected by Aspire)
- Hangfire dashboard: available at `/hangfire` in **all environments** — protected by `HangfireRoleAuthorizationFilter` (requires `ClaimTypes.Role = "Admin"` in the JWT). Anonymous and non-Admin requests receive 401/302.
- Scalar API docs: available at `/scalar/v1` in Development only

---

## 12. Fire-and-Forget Pattern

For non-critical side effects (view tracking, analytics):

```csharp
public sealed class ItemViewTracker(IServiceScopeFactory scopeFactory, ILogger<ItemViewTracker> logger)
    : IItemViewTracker
{
    public void Track(ItemId id)  // VOID — no async, no await at callsite
    {
        _ = Task.Run(async () =>
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                // ... do work
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "View tracking failed for item {Id}", id);
                // SWALLOW — never propagate; HTTP response must not be affected
            }
        });
    }
}
```

Rules:
- Method signature is VOID (no `Async` suffix)
- ALWAYS swallow exceptions (log only)
- ALWAYS use `IServiceScopeFactory` for DI scope
- Callsite: `_tracker.Track(id);` — no `await`, no `.Wait()`

---

## 13. Lockout Policy (Identity)

- `MaxFailedAccessAttempts = 5`
- `DefaultLockoutTimeSpan = 15 minutes`
- `Lockout.AllowedForNewUsers = true`
- `SignIn.RequireConfirmedEmail = true`

Login handler checks lockout state before validating credentials. After 5 consecutive failures, the account locks for 15 minutes regardless of whether the password is correct.

---

## 14. Known Gotchas

1. **IOutboxContext vs BaseModuleDbContext** — both jobs MUST use `GetServices<IOutboxContext>()`. Using the concrete base class breaks Identity.
2. **SaveChangesInterceptor registration** — add to `DbContextOptionsBuilder.AddInterceptors()` via DI, not `OnConfiguring`. The interceptor must be resolved from DI so it can inject dependencies.
3. **IdentityDbContext.OnModelCreating** — always call `base.OnModelCreating(modelBuilder)` FIRST, or Identity tables won't be configured.
4. **Mapster ProjectTo vs Adapt** — see Section 9. Wrong choice causes N+1 or missing SQL projections.
5. **Refresh token lookup** — tokens are stored HASHED. Always hash the presented raw value with `RefreshToken.HashToken(...)` before querying; never store or compare the raw token.
6. **ClockSkew = TimeSpan.Zero** — must be set on JWT validation options. Default 5-minute skew causes tokens to appear valid 5 minutes after expiry.
7. **FOR UPDATE SKIP LOCKED** — requires PostgreSQL 9.5+. Never use without `SKIP LOCKED` in a multi-instance deployment; without it, all instances serialize on the same lock.
8. **Named query filters require EF 10** — `HasQueryFilter(name, predicate)` is an EF 10 API. Earlier EF versions only support `HasQueryFilter(predicate)` (global, cannot be individually bypassed).
9. **CPM VersionOverride** — if you need a one-off version override in a single project, use `VersionOverride="x.y.z"` on `PackageReference`. Document WHY in a comment — it's a deviation from CPM.
10. **Testcontainers image pull** — first test run pulls Docker images; CI must have Docker available. Add a `docker pull postgres:17-alpine redis:7-alpine` step to warm the cache.
11. **EF migrations and Aspire** — `MigrateAsync()` runs before the app starts serving requests. If a migration fails, the app crashes at startup. Check container logs.
12. **JWT permission claims** — claims are emitted as `new Claim("permissions", "items:manage")`, one claim per permission. `HasPermission(string)` checks `ClaimsPrincipal.FindAll("permissions")`.
13. **UserManager.CreateAsync race condition** — email uniqueness is enforced by both UserManager (Identity) and the DB unique index. Always check `IdentityResult.Succeeded` before proceeding.
14. **Hangfire PostgreSQL storage** — requires the `HangfireSchema` to exist. The `Hangfire.PostgreSql` package creates it on startup. Don't create it manually.
15. **SMTP settings in tests** — `SmtpEmailSender` is replaced by `FakeEmailSender` in integration tests. Never add a real SMTP server requirement to tests.
16. **Assembly scanning for endpoints** — `AddEndpoints(Assembly)` scans for `IEndpoint` implementations. New endpoints are picked up automatically as long as they implement `IEndpoint` and the assembly is scanned.
17. **Feature flags in tests** — always inject `FakeFeatureManager` in `ConfigureTestServices`. Never rely on `appsettings.json` feature flags in integration tests — they're environment-dependent.
18. **ErrorOr pattern** — `ICommand<TResult>` and `IQuery<TResult>` return `ErrorOr<TResult>`. Handlers return `Error.Validation(...)`, `Error.NotFound(...)`, etc. The logging decorator logs warnings on error, info on success.
19. **Outbox type resolution** — `ProcessOutboxMessagesJob` uses `Type.GetType(AssemblyQualifiedName)`. If you rename or move a Contracts event TYPE after messages are queued, Type.GetType will return null and the message will be dead-lettered. Never rename queued event types without a migration strategy.
20. **BaseModuleDbContext interceptor wiring** — the interceptor is registered as Singleton in DI. Pass it via `DbContextOptionsBuilder.AddInterceptors(sp.GetRequiredService<ConvertDomainEventsToOutboxMessagesInterceptor>())` in the module's `AddDbContext` call.

21. **`IAuditable.CreatedAt`/`UpdatedAt` are `default(DateTime)` until `SaveChangesAsync`** — `BaseModuleDbContext.OnBeforeSaveChanges` sets them via the change tracker just before the DB write. If you read `item.CreatedAt` immediately after `Item.Create(...)` but before `SaveChangesAsync`, you'll see `DateTime.MinValue`. Never assert these timestamps in unit tests — assert them in integration tests after the save.

**Extra**: **ICacheService must be Singleton** — `RedisCacheService` wraps `IDistributedCache` which is stateless. Registering it as `Scoped` or `Transient` works at runtime but adds unnecessary allocation per-request. More importantly, if you inject `ICacheService` into a Singleton service (e.g., a background job), you MUST register it as Singleton too — consuming a Scoped from a Singleton will throw at runtime.

---

## 15. Git Workflow and Conventional Commits

This project uses **Husky.Net** (a .NET local tool — no Node.js) for git hooks. Hooks are installed automatically when you run `dotnet restore`. The `CI` environment variable skips the install in CI.

### Commit format

```
type(scope)?: description

feat(auth): add email confirmation endpoint
fix: correct cursor pagination off-by-one
feat!: remove deprecated v1 login endpoint  ← breaking change
chore: skip ci                              ← skips release entirely
```

Valid types: `build · chore · ci · docs · feat · fix · perf · refactor · revert · style · test`

Scope is optional and must be lowercase alphanumeric (`a-z0-9._-`).

### Hooks

- **commit-msg**: validates the format on every commit. Merge commits are allowed.
- **pre-push**: runs unit + architecture tests (NOT integration tests — those need Docker in CI).

### Branch strategy

| Branch | Label | Release type |
|--------|-------|-------------|
| `main` | (none) | Stable: `v1.2.0` |
| `staging` | `rc` | Release Candidate: `v1.2.0-rc.3` |
| `develop` | `alpha` | Pre-release: `v1.3.0-alpha.7` |
| `feature/*` | branch name | No release — inherit increment from develop |

---

## 16. CI/CD and GitVersion

### GitVersion — automatic semantic versioning

`GitVersion.yml` maps commit types to version bumps:
- `feat:` → **minor** bump
- `fix:`, `refactor:`, `perf:`, etc. → **patch** bump
- `feat!:` or `BREAKING CHANGE` in footer → **major** bump
- `chore: skip ci` or `docs: no bump` → **no bump**

Version is computed from the full git history and branch label:
```
main    → 1.2.0
staging → 1.2.0-rc.3
develop → 1.3.0-alpha.7
```

### Critical gotcha: fetch-depth: 0

**Every CI workflow must set `fetch-depth: 0`** on the checkout step. Without the full history, GitVersion cannot see prior tags and silently produces wrong versions (typically `0.1.0` for every commit).

```yaml
- uses: actions/checkout@v4
  with:
    fetch-depth: 0   # REQUIRED — do not remove
```

### CI environment variable

All CI workflows set `CI: "true"` on the `dotnet restore` step. This prevents Husky from trying to install git hooks in the CI environment (which would fail because `.git` isn't writable in containers).

```yaml
- run: dotnet restore
  env:
    CI: "true"
```

### GitHub Environments

Workflows include `deploy-production` and `deploy-staging` jobs that target GitHub Environments (`environment: production`, `environment: staging`). These require manual approval before the deploy step runs. Configure required reviewers in GitHub → Settings → Environments.

### Smoke test

`scripts/smoke-test.sh` validates the deployed API end-to-end: health, register, login, refresh token, logout, token revocation, and anti-enumeration assertions. Run it after every deploy:

```bash
BASE_URL=https://your-app.example.com ./scripts/smoke-test.sh
```

Extend the `# Add your domain-specific tests below` section for your project's endpoints.

---

## 17. Docker Alternative (without Aspire)

If you don't have the Aspire workload installed, use Docker Compose for local infrastructure:

```bash
docker compose up -d                        # starts Postgres + pgAdmin + Redis + RedisCommander
dotnet run --project src/Api --launch-profile docker
```

The `docker` launch profile sets `ASPNETCORE_ENVIRONMENT=Docker`, which loads `appsettings.Docker.json`:
- `ConnectionStrings:Database` → `localhost:5432`
- `ConnectionStrings:Cache` → `localhost:6379`

For a full containerized stack (API included):

```bash
JWT_SECRET="your-secret" docker compose -f docker-compose.full.yml up --build
```

The Dockerfile uses multi-stage build (SDK → publish → ASP.NET runtime) and runs as a non-root user. The `COPY` order is designed for Docker layer caching: project files first, then source — so `dotnet restore` is only re-run when `.csproj` files change.
