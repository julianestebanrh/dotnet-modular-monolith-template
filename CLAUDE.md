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
- `Login` always returns "Invalid credentials", never distinguishes between wrong password, unconfirmed email, or locked account — every rejection branch is also **timing-equalized** (a real or dummy PBKDF2 verification runs in all four branches — `user is null`, `!user.EmailConfirmed`, `user.IsLockedOut`, and `!passwordValid` — so response latency is identical). Without the equalization, response timing alone would let an attacker enumerate which accounts exist and which are locked out. → `AuthEndpointsTests.Login_WithUnconfirmedEmail_StillReturnsGenericError`, `Login_WithLockedOutAccount_StillReturnsGenericError`, `Login_WithInvalidPassword_Returns400WithGenericMessage`, `Login_WithNonExistentEmail_Returns400WithSameGenericMessage`.
- `ResetPassword` collapses "email not registered" and "email registered, invalid/expired token" into the same generic `Identity.InvalidToken` response — the two bodies are byte-identical. Password-policy feedback (e.g. `PasswordRequiresUpper`) still surfaces when the caller already proved possession of a real emailed reset link (token validation succeeded), so legitimate users get useful errors without leaking account existence. → `AuthEndpointsTests.ResetPassword_WithNonExistentEmail_ReturnsGenericInvalidTokenError`, `ResetPassword_WithExistingEmailAndGarbageToken_ReturnsByteIdenticalBodyToNonExistentEmailCase`, `ResetPassword_WithValidTokenAndWeakPassword_ReturnsSpecificPasswordPolicyError`.

### Refresh Token Rotation

- Every successful `/identity/refresh` call: revoke old row, insert new row, issue new JWT — atomically
- Every `/identity/logout` call: revoke the refresh token row immediately (with an ownership check — see "Refresh-Token Ownership on Logout" below)
- Refresh tokens stored in DB (not Redis): durable, auditable, revocable
- Tokens are stored as **SHA-256 hashes** (`RefreshToken.HashToken`) — the raw value is returned once to the client and never persisted. A leaked DB cannot be replayed against the API.
- **Reuse detection (theft signal)** — presenting a *revoked* refresh token revokes ALL of the user's other active tokens (the whole stolen chain dies). A merely-*expired* (not revoked) token just rejects that one request and leaves every other active session for the same user untouched. The two cases used to share a single `!IsActive` branch — the conflation was an availability bug hidden inside a security control, where one device's natural expiry used to nuke every other device for the same user. Don't merge them back together — see gotcha 28. → `AuthEndpointsTests.RefreshToken_Reuse_RevokesEntireFamily_SubsequentRefreshFails` and `RefreshToken_NaturalExpiry_DoesNotRevokeOtherActiveSessions` assert the split.

### Access-Token Revocation at Logout

`/auth/logout` revokes BOTH the caller's access token AND the presented refresh token. The JWT lifetime validator alone cannot reject a stolen-but-unexpired access token, so logout denylists the caller's `jti` in Redis and the bearer pipeline checks the denylist on every subsequent request:

- `ITokenRevocationService.RevokeAsync(jti, expiresAtUtc)` writes `revoked-jti:{jti} = true` via `ICacheService.SetAsync(...)` with TTL = `expiresAt - now` (so the cache entry can be garbage-collected the moment natural lifetime would reject the token anyway). Past-or-now expiries skip the write — the token is already invalid and a non-positive TTL could misbehave depending on the `ICacheService` backend.
- `IdentityModule.cs` wires `JwtBearerEvents.OnTokenValidated` to consult the denylist. The event fires AFTER signature/issuer/audience/lifetime validation, so it only ever sees otherwise-valid tokens. Missing `jti` fails open (the absence of a `jti` claim is the only signal there — every other validator still gates token validity). Hit → `context.Fail("Token has been revoked.")`.
- `LogoutEndpoint` extracts the `jti` + `exp` from the authenticated `ClaimsPrincipal` and passes them via `LogoutCommand.JwtId` + `JwtExpiresAt`. The handler denylists the JTI independently of the refresh-token ownership check — a session-hijacker authenticated as themselves is revoking their OWN access token, which is always the right thing to do.

→ `TokenRevocationServiceTests.RevokeAsync_WhenExpiryIsInTheFuture_CallsCacheSetWithPositiveTtl` and friends cover the service in isolation; `AuthEndpointsTests.AccessToken_IsRejectedAfterLogout` proves the end-to-end contract (a logged-out access token is rejected with 401 even though it is still within `JwtSettings:AccessTokenMinutes`).

### Refresh-Token Ownership on Logout

`LogoutCommand` now carries `CallerUserId` (the endpoint extracts it from the `sub` claim on the validated JWT). The handler revokes the presented refresh-token row ONLY when it belongs to the caller (`refreshToken.UserId == command.CallerUserId`). On ownership mismatch the handler silently skips revocation AND still returns 204 — branching the response would create a new oracle that would let an attacker probe which raw refresh-token values belong to someone else by observing whether a follow-up refresh succeeds. → `AuthEndpointsTests.Logout_WithAnotherUsersRefreshToken_DoesNotRevokeIt`.

### Baseline Security Headers

`SecurityHeaderExtensions.UseProductionSecurityHeaders` is wired into the pipeline right after `UseProductionForwardedHeaders` and before `UseResponseCompression`, so every response — including error responses from the global exception handler — carries the headers below. The other baseline headers have no caching risk and run unconditionally; CSP is report-only in Development so iteration isn't blocked; **HSTS is excluded from Development** on purpose — see gotcha 29.

- `X-Content-Type-Options: nosniff`, `X-Frame-Options: DENY`, `Referrer-Policy: no-referrer` — unconditional
- `Content-Security-Policy` — enforced in every non-Development environment; report-only (`Content-Security-Policy-Report-Only`) in Development
- `Strict-Transport-Security: max-age=63072000; includeSubDomains; preload` — non-Development only; `max-age` is **pinned to 2 years** in `HstsMaxAgeInSeconds` (hstspreload.org's recommended value for durable preload-list membership; a future NetEscapades upgrade that lowers the default will fail the header-value test below)

→ `SecurityHeaderExtensionsTests.BuildPolicy_Production_IncludesHsts`, `BuildPolicy_Production_HstsHeaderValue_ContainsPreloadAndPinnedMaxAge`, `BuildPolicy_Development_ExcludesHsts`; `HstsEmissionTests.*` and `ProductionEnvironmentSecurityHeaderTests.*` assert end-to-end emission.

### AppSettings:BaseUrl (HTTPS in Production)

`AppSettings.BaseUrl` is embedded in password-reset and email-confirmation emails. In Production it MUST be an absolute `https://` URI — anything else (http://, relative, empty) makes `IdentityModule.cs`'s `Validate<IHostEnvironment>(...)` reject the host at startup. Non-Production environments (Development, Staging, Docker, Testing) keep http:// working for local iteration. Mirrors the `ForwardedHeadersExtensions.DecideAction` fail-closed contract from gotcha 27.

→ `AppSettingsSchemeValidatorTests.IsValidHttpsInProduction_*` (unit) and `AppSettingsHttpsStartupValidationTests.ProductionWithHttpBaseUrl_*` (integration).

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

### Rollback Policy (forward-only)

Production schema changes are **forward-only**. A failed or incorrect migration is corrected by a **new compensating forward migration**, never by a down-migration. This change does not add down-migration tooling or testing — once a migration has shipped to any environment, it is treated as immutable history.

Before deploying a migration to any shared environment (staging, production):

1. Generate the SQL and review it as a team:
   ```bash
   dotnet ef migrations script <from> <to> --project src/Modules/Identity --startup-project src/Api --context IdentityModuleDbContext
   ```
2. Confirm the expected schema impact matches the migration's stated intent (column adds, index changes, etc.).
3. If a defect is found after merge, write a NEW forward migration that corrects the schema — do not edit the shipped migration's history.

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

Legend: 🛡️ = mitigated by code or CI — caught automatically. ⚠️ = convention — developer must follow manually.

1. 🛡️ **IOutboxContext vs BaseModuleDbContext** — both jobs MUST use `GetServices<IOutboxContext>()`. Using the concrete base class breaks Identity. → `OutboxCompletenessTests` catches missing registrations.
2. 🛡️ **SaveChangesInterceptor registration** — add to `DbContextOptionsBuilder.AddInterceptors()` via DI, not `OnConfiguring`. The interceptor must be resolved from DI so it can inject dependencies. → `InterceptorWiringTests` catches incorrect wiring per module.
3. ⚠️ **IdentityDbContext.OnModelCreating** — always call `base.OnModelCreating(modelBuilder)` FIRST, or Identity tables won't be configured.
   ```csharp
   // ✅ CORRECT
   protected override void OnModelCreating(ModelBuilder modelBuilder)
   {
       base.OnModelCreating(modelBuilder); // must be first
       modelBuilder.HasDefaultSchema("identity");
   }
   // ❌ WRONG — Identity tables silently missing
   protected override void OnModelCreating(ModelBuilder modelBuilder)
   {
       modelBuilder.HasDefaultSchema("identity");
       base.OnModelCreating(modelBuilder);
   }
   ```
4. ⚠️ **Mapster ProjectTo vs Adapt** — see Section 9. Wrong choice causes N+1 or missing SQL projections.
   ```csharp
   // ✅ CORRECT — translates to SQL, only fetches needed columns
   var items = await dbContext.Items.AsNoTracking()
       .ProjectTo<ItemDto>(TypeAdapterConfig.GlobalSettings)
       .ToListAsync(ct);
   // ❌ WRONG — fetches ALL columns, then maps in memory
   var items = (await dbContext.Items.ToListAsync(ct)).Adapt<List<ItemDto>>();
   ```
5. ⚠️ **Refresh token lookup** — tokens are stored HASHED. Always hash the presented raw value with `RefreshToken.HashToken(...)` before querying; never store or compare the raw token.
   ```csharp
   // ✅ CORRECT
   var hashed = RefreshToken.HashToken(rawTokenFromClient);
   var token = await dbContext.RefreshTokens.FirstOrDefaultAsync(t => t.TokenHash == hashed, ct);
   // ❌ WRONG — raw token is never stored; query always returns null (silent auth failure)
   var token = await dbContext.RefreshTokens.FirstOrDefaultAsync(t => t.TokenHash == rawTokenFromClient, ct);
   ```
6. ⚠️ **ClockSkew = TimeSpan.Zero** — must be set on JWT validation options. Default 5-minute skew causes tokens to appear valid 5 minutes after expiry. Already set in `AddIdentityInfrastructure` — only relevant if you add a second JWT validation context.
7. ⚠️ **FOR UPDATE SKIP LOCKED** — requires PostgreSQL 9.5+. Never use without `SKIP LOCKED` in a multi-instance deployment; without it, all instances serialize on the same lock. Already in `ProcessOutboxMessagesJob` — only relevant if you write your own batch query.
8. ⚠️ **Named query filters require EF 10** — `HasQueryFilter(name, predicate)` is an EF 10 API. Earlier EF versions only support `HasQueryFilter(predicate)` (global, cannot be individually bypassed).
9. ⚠️ **CPM VersionOverride** — if you need a one-off version override in a single project, use `VersionOverride="x.y.z"` on `PackageReference`. Document WHY in a comment — it's a deviation from CPM.
10. 🛡️ **Testcontainers image pull** — first test run pulls Docker images. All three CI workflows include a warmup step before integration tests: `docker pull postgres:17-alpine && docker pull redis:7-alpine`.
11. ⚠️ **EF migrations and Aspire** — `MigrateAsync()` runs before the app starts serving requests. If a migration fails, the app crashes at startup. Check container logs.
12. ⚠️ **JWT permission claims** — claims are emitted one per permission. `HasPermission(string)` uses `FindAll`, not `FindFirst`.
    ```csharp
    // ✅ CORRECT — FindAll handles multiple claims with the same type
    var has = principal.FindAll("permissions").Any(c => c.Value == permission);
    // ❌ WRONG — FindFirst only checks the first claim; silently misses the rest
    var has = principal.FindFirst("permissions")?.Value == permission;
    ```
13. ⚠️ **UserManager.CreateAsync race condition** — email uniqueness is enforced by both UserManager and the DB unique index. Always check `IdentityResult.Succeeded`.
    ```csharp
    // ✅ CORRECT
    var result = await userManager.CreateAsync(user, password);
    if (!result.Succeeded) return result.Errors.Select(...).ToList();
    // ❌ WRONG — proceeds even if creation failed; next call throws NullReferenceException
    await userManager.CreateAsync(user, password);
    await userManager.AddToRoleAsync(user, Roles.User);
    ```
14. ⚠️ **Hangfire PostgreSQL storage** — requires the `HangfireSchema` to exist. The `Hangfire.PostgreSql` package creates it on startup. Don't create it manually.
15. 🛡️ **SMTP settings in tests** — `SmtpEmailSender` is replaced by `FakeEmailSender` in `IntegrationTestFixture`. Real SMTP is never required in tests.
16. 🛡️ **Assembly scanning for endpoints** — `AddEndpoints(Assembly)` scans for `IEndpoint` implementations. → `NamingConventionTests.Endpoints_ShouldEndWithEndpoint_AndBeSealed` catches any `*Endpoint` class missing the interface.
17. 🛡️ **Feature flags in tests** — `FakeFeatureManager` is injected globally in `IntegrationTestFixture`. Never rely on `appsettings.json` feature flags in integration tests — they're environment-dependent.
18. ⚠️ **ErrorOr pattern** — `ICommand<TResult>` and `IQuery<TResult>` return `ErrorOr<TResult>`. Handlers return `Error.Validation(...)`, `Error.NotFound(...)`, etc. The logging decorator logs warnings on error, info on success.
19. 🛡️ **Outbox type resolution** — All events in `Shared/Contracts` carry `[EventTypeName("module.noun")]` so the stored key is a stable alias, not the `AssemblyQualifiedName`. The job resolves via attribute first, then falls back to `Type.GetType` for legacy messages. → `OutboxCompletenessTests.AllContractEvents_MustHaveEventTypeNameAttribute` enforces the attribute on new events.
20. 🛡️ **BaseModuleDbContext interceptor wiring** — the interceptor is registered as Singleton in DI. Pass it via `DbContextOptionsBuilder.AddInterceptors(sp.GetRequiredService<ConvertDomainEventsToOutboxMessagesInterceptor>())` in the module's `AddDbContext` call. → `InterceptorWiringTests` catches missing wiring per module.

21. ⚠️ **`IAuditable.CreatedAt`/`UpdatedAt` are `default(DateTime)` until `SaveChangesAsync`** — `BaseModuleDbContext.OnBeforeSaveChanges` sets them via the change tracker just before the DB write.
    ```csharp
    // ✅ CORRECT — assert after save in integration test
    await dbContext.SaveChangesAsync();
    item.CreatedAt.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromSeconds(1));
    // ❌ WRONG — CreatedAt is DateTime.MinValue here, unit test will always fail
    var item = Item.Create("name", userId);
    item.CreatedAt.Should().NotBe(default);
    ```

22. ⚠️ **Endpoint routes are RELATIVE** — `MapEndpoints()` creates the versioned route group `api/v{version:apiVersion}`. Endpoint files must use relative paths only.
    ```csharp
    // ✅ CORRECT → resolves to /api/v1/auth/login
    app.MapPost("auth/login", ...);
    // ❌ WRONG → resolves to /api/v1/api/v1/auth/login (doubled prefix, always 404)
    app.MapPost("api/v1/auth/login", ...);
    ```

23. 🛡️ **`TimeProvider` instead of `DateTime.UtcNow`** — Inject `TimeProvider` in handlers and call `timeProvider.GetUtcNow().UtcDateTime`. Domain methods receive `DateTime utcNow` as a plain parameter. Use `OutboxMessage.Create(event, utcNow)` for manual outbox writes. Infrastructure code (jobs, DbContext) may use `DateTime.UtcNow` for operational timestamps. → `DomainPurityTests.ModuleAndDomainCode_ShouldNotUseDateTimeUtcNow` catches violations in Modules and Shared.Domain.
    ```csharp
    // ✅ CORRECT — mockable in unit tests with FakeTimeProvider
    internal sealed class MyHandler(TimeProvider timeProvider) : ICommandHandler<...>
    {
        public async Task<ErrorOr<...>> Handle(MyCommand cmd, CancellationToken ct)
        {
            var utcNow = timeProvider.GetUtcNow().UtcDateTime;
            dbContext.OutboxMessages.Add(OutboxMessage.Create(myEvent, utcNow));
        }
    }
    // ❌ WRONG — not mockable; tests are non-deterministic
    var utcNow = DateTime.UtcNow;
    ```

24. 🛡️ **Inbox handler key** — All `IEventHandler<T>` implementations carry `[InboxHandlerKey("module.noun.handler")]` so the deduplication key is stable across renames. → `OutboxCompletenessTests.AllEventHandlers_MustHaveInboxHandlerKeyAttribute` enforces the attribute on new handlers.
    ```csharp
    // ✅ CORRECT — key never changes even if class is renamed
    [InboxHandlerKey("notifications.user-registered.handler")]
    public sealed class UserRegisteredEventHandler : IEventHandler<UserRegisteredEvent> { ... }
    // ❌ WRONG — key is FullName; renaming the class invalidates existing inbox records
    public sealed class UserRegisteredEventHandler : IEventHandler<UserRegisteredEvent> { ... }
    ```

25. ⚠️ **`EnableRetryOnFailure()` on every module's `UseNpgsql(...)`** — a transient network blip to Postgres (connection reset, brief unavailability) throws immediately without it; production traffic will see real request failures for something a retry would have absorbed. Every module's `AddDbContext<TContext>` call passes it as the `npgsqlOptionsAction`. **Gotcha**: it is incompatible with explicit `Database.BeginTransactionAsync()` — retrying re-executes the whole transaction, so EF Core throws `InvalidOperationException` if you start one manually without wrapping it in `context.Database.CreateExecutionStrategy().ExecuteAsync(...)`. This codebase has no explicit transactions (every write is a single `SaveChangesAsync()` call, which is its own implicit transaction), so plain `EnableRetryOnFailure()` is safe as-is — if you ever add a multi-`SaveChangesAsync()` unit of work with a manual transaction, wrap it in an execution strategy or this will break at runtime, not compile time.
    ```csharp
    // ✅ CORRECT — every module's DbContext registration
    services.AddDbContext<YourModuleDbContext>((sp, options) =>
    {
        options.UseNpgsql(
                   configuration.GetConnectionString("appdb"),
                   npgsql => npgsql.EnableRetryOnFailure())
               .UseSnakeCaseNamingConvention();
    });
    // ❌ WRONG — no resilience against transient Postgres connection failures
    options.UseNpgsql(configuration.GetConnectionString("appdb"))
           .UseSnakeCaseNamingConvention();
    ```

26. 🛡️ **Credential-shaped command properties must carry `[property: SensitiveData]`** — audit logging is DEFAULT-ON, and `AuditCommandHandlerDecorator` serializes the whole command into the `shared.audit_logs` jsonb column. The attribute is the only thing that stops a plaintext password from being persisted, and it is applied by hand. → `AuditSafetyTests.CommandProperties_WithCredentialNames_MustCarrySensitiveDataAttribute` fails the build when a property whose name contains `password`, `token`, `secret`, `apikey`, `passphrase`, `privatekey`, `credential`, `otp` or `cvv` is missing it. Extend `CredentialNameFragments` when your domain adds a new kind of secret.
    ```csharp
    // ✅ CORRECT — the property: target is required; the attribute only targets properties
    public sealed record ResetPasswordCommand(
        string Email,
        [property: SensitiveData] string Token,
        [property: SensitiveData] string NewPassword) : ICommand<Success>;
    // ❌ WRONG — plaintext password lands in shared.audit_logs, and before this test existed every
    //    other test still passed
    public sealed record ChangePasswordCommand(string NewPassword) : ICommand<Success>;
    ```
    **Companion trap**: `SensitiveDataRedactor` does NOT recurse. A nested type hides its `[SensitiveData]` from the redactor, so the marker silently stops working one level down. → `AuditSafetyTests.CommandProperties_MustBeTypesTheRedactorCanSafelyRepresent` restricts command properties to scalars for exactly this reason. If you need a nested type in a command, make the redactor recurse FIRST, then relax the test — never suppress it.
    ```csharp
    // ❌ WRONG — attribute is correct, and STILL leaks: the redactor copies Credentials whole
    public sealed record LoginCommand(string Email, Credentials Credentials) : ICommand<LoginResponse>;
    public sealed record Credentials([property: SensitiveData] string Password);
    ```
    **Audit-exempt escape hatch**: `ISkipAudit` is the marker that disables audit logging entirely for a command — and with it, both rules above. A future command that legitimately needs high-frequency, non-audited writes AND happens to carry a credential-shaped property would leak with no test able to catch it (the audit row never lands, so neither the credential-name guard nor the redactor-safety guard ever runs against it). Today nothing implements it. → `AuditSafetyTests.NoCommand_ShouldImplementISkipAudit` enforces the empty set — don't relax it without consciously revisiting why the new command has no credential-shaped properties.

27. 🛡️ **An empty `ForwardedHeaders` allowlist means "trust every source", not "trust nothing"** — ASP.NET Core's `ForwardedHeadersMiddleware.ApplyForwarders` only enforces a source-IP allowlist when `checkKnownIps = KnownIPNetworks.Count > 0 || KnownProxies.Count > 0`. With both lists empty, the rejection branch is unreachable and **every `X-Forwarded-For` from every source is honoured**. `RateLimitingExtensions.ClientKey` partitions on `HttpContext.Connection.RemoteIpAddress`, so the rate limiter is trivially bypassable by rotating a request header. The clear-then-repopulate pattern in `ForwardedHeadersExtensions.BuildForwardedHeadersOptions` is dangerous on its own — its net effect is the OPPOSITE of its comment when the `ForwardedHeaders` config section is missing or empty: it makes the app less safe than the framework default. The three-layer fail-closed contract in `ForwardedHeadersExtensions.UseProductionForwardedHeaders` is the ONLY thing standing between an unconfigured deployment and an attacker-controlled source IP. **Breaking change for anyone already running the template in Production without `ForwardedHeaders:KnownProxies` / `KnownNetworks` set**: the app will now refuse to start. Configure at least one of:
    ```json
    // appsettings.Production.json — operator-facing configuration shape
    {
      "ForwardedHeaders": {
        "KnownProxies": [ "10.0.0.1" ],          // your proxy's IP, or
        "KnownNetworks": [ "10.0.0.0/8" ]        // a CIDR covering a proxy farm
      }
    }
    ```
    ```bash
    # …or via env vars (preferred for Production)
    ForwardedHeaders__KnownProxies__0=10.0.0.1
    ForwardedHeaders__KnownNetworks__0=10.0.0.0/8
    ```
    → `ForwardedHeadersExtensionsTests.DecideAction_*` unit tests assert the three branches; `UnconfiguredForwardedHeadersTests` asserts the integration behaviour; `ForwardedHeadersStartupValidationTests` asserts the Production fail-fast message names both `ForwardedHeaders:KnownProxies` and `ForwardedHeaders:KnownNetworks` so an operator can act on it without reading source code. Do NOT add a way to "silently opt out of the Production fail-fast" — that would re-introduce the trap.

28. 🛡️ **Refresh-token reuse detection vs natural expiry are NOT the same branch** — `RefreshTokenCommandHandler` checks `existingToken.IsRevoked` and `existingToken.IsExpired(utcNow)` as SEPARATE conditions. Only the first triggers the family-wide revocation that kills the user's other active tokens; the second rejects the one presented token and leaves every other active session for the same user untouched. The pre-fix code conflated them under a single `!IsActive` branch — a real availability bug hidden inside a security control, where one device's natural token expiry would nuke every other device for the same user. Same shape of trap as gotcha 27: "don't collapse these two conditions." Don't "simplify" the handler by merging the conditions back together. → `AuthEndpointsTests.RefreshToken_Reuse_RevokesEntireFamily_SubsequentRefreshFails` and `RefreshToken_NaturalExpiry_DoesNotRevokeOtherActiveSessions` assert the split end-to-end.

29. 🛡️ **`auth/refresh` is rate-limited by IP, not by account** — five auth endpoints share `RequireRateLimiting("auth-policy")`, but only four of them carry an `email` field the partitioner can use. `RefreshTokenCommand` posts just a raw refresh-token string, so `AuthAccountRateLimitKeyMiddleware` finds no email and the policy falls back to `RemoteIpAddress` (the pre-PR-#14 behaviour for that one endpoint, retained on purpose). If you add a sixth auth endpoint that has no `email` field, expect the same fallback. Re-read `RateLimitingExtensions.AuthPolicyKey` and its IP fallback BEFORE adding the endpoint, not after you ship a route an attacker can rotate IPs against. → `AuthAccountRateLimitTests.RefreshToken_WithoutEmailField_PartitionsByIp_NotBlocked` asserts the fallback; the four account-partitioned endpoints are covered by `SameEmail_DifferentForwardedIps_SharesOneRateLimitBucket`.

30. 🛡️ **HSTS is deliberately excluded from Development** — `SecurityHeaderExtensions.BuildProductionSecurityHeaderPolicy` only adds `Strict-Transport-Security` outside Development, even though every other baseline header (X-Content-Type-Options, X-Frame-Options, Referrer-Policy) is unconditional. The reason: a dev machine behind a local reverse proxy that emits `X-Forwarded-Proto: https` would have its browser cache the directive for the **full 2 years** (the pinned `HstsMaxAgeInSeconds = 63_072_000`), locking that developer out of plain-HTTP local development. Don't "simplify" by making HSTS unconditional — a single dev's accidental cache hit is a multi-year work blockage. → `SecurityHeaderExtensionsTests.BuildPolicy_Development_ExcludesHsts` asserts Development stays HSTS-free; `BuildPolicy_Production_HstsHeaderValue_ContainsPreloadAndPinnedMaxAge` pins the value in non-Development; `HstsEmissionTests.*` and `ProductionEnvironmentSecurityHeaderTests.*` assert end-to-end emission.

**Extra**: 🛡️ **ICacheService must be Singleton** — `RedisCacheService` wraps `IDistributedCache` which is stateless. More importantly, if you inject `ICacheService` into a Singleton service (e.g., a background job), you MUST register it as Singleton too — consuming a Scoped from a Singleton will throw at runtime. → `RegistrationTests.ICacheService_MustBeRegisteredAsSingleton` catches incorrect lifetime.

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

**Every branch-push CI workflow (`ci-develop.yml`, `ci-staging.yml`, `ci-main.yml`) must set `fetch-depth: 0`** on the checkout step. Without the full history, GitVersion cannot see prior tags and silently produces wrong versions (typically `0.1.0` for every commit).

```yaml
- uses: actions/checkout@v4
  with:
    fetch-depth: 0   # REQUIRED — do not remove
```

### PR validation workflow (`ci-pr.yml`)

Triggers on `pull_request` (any base branch — this covers stacked/chained PRs whose base is a feature branch, not just `develop`/`staging`/`main`). It runs the same three test layers as the branch-push workflows but deliberately:

- Has **no GitVersion step** — no version is computed, so `fetch-depth: 0` is not needed.
- Has **no release/tag creation step** — `softprops/action-gh-release` only runs on the branch-push workflows, never on a PR.
- Uses `permissions: contents: read` (least privilege) instead of `contents: write`.

This exists because `ci-develop.yml`/`ci-staging.yml`/`ci-main.yml` only trigger on `push` to their exact branch — a PR against a feature branch gets **zero CI signal** without this separate workflow. Don't merge the PR workflow's test steps back into the branch-push workflows; keep release logic and PR validation logic separate so every PR push doesn't attempt to cut a release/tag.

### CI environment variable

All CI workflows set `CI: "true"` on the `dotnet restore` step. This prevents Husky from trying to install git hooks in the CI environment (which would fail because `.git` isn't writable in containers).

```yaml
- run: dotnet restore
  env:
    CI: "true"
```

### Code coverage

All four workflows collect coverage with `--collect:"XPlat Code Coverage" --results-directory ./coverage/<layer>` (one layer each for unit, architecture, integration), aggregate it into an HTML report with ReportGenerator, and publish `./coverage` as an artifact. Coverage is **observation only** — there is no threshold and no gate (REQ-CC-01), so the report step carries `continue-on-error: true`.

Three things make this work, and all three were broken at once when the feature first shipped:

1. **`reportgenerator` must be in the tool manifest.** It lives in `dotnet-tools.json` alongside `husky`, and every workflow runs `dotnet tool restore` after `dotnet restore`. Without it the step dies with `Cannot find a tool in the manifest file that has a command named 'reportgenerator'`.
2. **Each ReportGenerator switch must be its own argument.** Quoting them all together is silently fatal:
   ```yaml
   # ✅ CORRECT — three arguments; the quotes only protect the glob from the shell
   run: dotnet tool run reportgenerator -reports:'./coverage/**/coverage.cobertura.xml' -targetdir:./coverage/report -reporttypes:Html
   # ❌ WRONG — one argument. ReportGenerator treats the whole string as the value of -reports,
   #    matches no files, reports "No target directory specified", and exits 0. Green, and useless.
   run: dotnet tool run reportgenerator "-reports:./coverage/**/coverage.cobertura.xml -targetdir:./coverage/report -reporttypes:Html"
   ```
3. **The artifact must upload `./coverage`, not `./coverage/report`.** `./coverage/report` is ReportGenerator's *output* directory — it does not exist unless the report step succeeded. Uploading it means a failed report step publishes nothing at all, which defeats the whole point of `continue-on-error`. Uploading `./coverage` ships the raw `.cobertura.xml` files either way.

**The general lesson**: `continue-on-error: true` plus a fallback path that only exists on success produces a step that is structurally incapable of ever reporting itself broken. Whenever you mark a step `continue-on-error`, verify the fallback by actually failing the step — never by asserting the fallback works in a comment.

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

---

## 18. TimeProvider

`TimeProvider.System` is registered as a Singleton in `SharedInfrastructureExtensions.cs`. All time-dependent handlers and services inject `TimeProvider` — never call `DateTime.UtcNow` directly.

```csharp
// Handler — inject and call GetUtcNow()
internal sealed class MyCommandHandler(TimeProvider timeProvider, ...) : ICommandHandler<...>
{
    public async Task<ErrorOr<...>> Handle(MyCommand command, CancellationToken ct)
    {
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        entity.DoSomething(utcNow);
        // ...
    }
}

// Domain method — receives DateTime, not TimeProvider (keeps Domain pure)
public void Deactivate(DateTime utcNow)
{
    DeactivatedAt = utcNow;
}
```

Unit test pattern — deterministic time:
```csharp
var fixedUtcNow = new DateTime(2024, 1, 15, 12, 0, 0, DateTimeKind.Utc);
var timeProvider = new FakeTimeProvider(fixedUtcNow);
var handler = new MyCommandHandler(timeProvider, ...);
```

**Rules**:
- NEVER call `DateTime.UtcNow` in handlers or domain methods
- Domain methods take `DateTime utcNow` as parameter — they don't know about `TimeProvider`
- `FakeTimeProvider` is from `Microsoft.Extensions.TimeProvider.Testing` — no custom mock needed

---

## 19. Cursor-Based Pagination

All list endpoints use cursor pagination. `PagedResult<T>` is the universal response wrapper.

```csharp
public sealed record PagedResult<T>(IReadOnlyList<T> Items, string? NextCursor);
```

Cursor format (opaque to clients): Base64-encoded `{ticks}:{guid}`, implemented in `CursorHelper` (`Shared/Application/Pagination/`).

### Standard query pattern

```csharp
// 1. Decode cursor into filter condition
if (!string.IsNullOrEmpty(query.Cursor))
{
    var (createdAt, id) = CursorHelper.Decode(query.Cursor);
    queryable = queryable.Where(x =>
        x.CreatedAt < createdAt || (x.CreatedAt == createdAt && x.Id < id));
}

// 2. Sort — always consistent DESC + secondary key for uniqueness
queryable = queryable.OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id);

// 3. Take N+1 — detects next page without a COUNT query
var raw = await queryable.Take(query.PageSize + 1).ToListAsync(ct);

// 4. Build result
var hasNext = raw.Count > query.PageSize;
var items = hasNext ? raw.Take(query.PageSize).ToList() : raw;
var nextCursor = hasNext ? CursorHelper.Encode(items[^1].CreatedAt, items[^1].Id) : null;
return new PagedResult<YourDto>(items, nextCursor);
```

**Rules**:
- Sort MUST be `CreatedAt DESC, Id DESC` — stable, unique, cursor-compatible
- Use `Take(pageSize + 1)` — never issue a `COUNT(*)` for pagination
- `NextCursor` is `null` on the last page — clients stop when `NextCursor` is null

---

## 20. Caching — ICacheableQuery Pattern

Opt-in query caching via the `CachingQueryHandlerDecorator`. Register with `AddCachedQueryHandler` — this changes the pipeline from `Logging → Handler` to **`Cache → Logging → Handler`**.

A cache HIT returns immediately and skips Logging. A MISS goes through Logging → Handler and stores the result.

### Making a query cacheable

```csharp
// 1. Implement ICacheableQuery<TResult> instead of IQuery<TResult>
public sealed record GetProductsQuery(string? Cursor, int PageSize = 20)
    : ICacheableQuery<PagedResult<ProductDto>>
{
    public string CacheKey => $"products:{Cursor ?? "start"}:{PageSize}";
    public TimeSpan CacheDuration => TimeSpan.FromMinutes(5);
}

// 2. Register with AddCachedQueryHandler (not AddQueryHandler)
services.AddCachedQueryHandler<GetProductsQuery, PagedResult<ProductDto>, GetProductsQueryHandler>();
```

### Cache invalidation on write

```csharp
internal sealed class CreateProductCommandHandler(ICacheService cache, ...) : ICommandHandler<...>
{
    public async Task<ErrorOr<...>> Handle(CreateProductCommand command, CancellationToken ct)
    {
        // ...save entity...
        await cache.RemoveAsync($"products:start:{command.DefaultPageSize}", ct);
        return result;
    }
}
```

**Rules**:
- `CacheKey` MUST be globally unique — prefix with module/resource
- Never cache user-specific data with a shared key — user A would see user B's results
- `ICacheService` is Singleton — safe to inject in background jobs (see Gotcha Extra)
- Cacheable queries are BEST SUITED for admin/read-heavy endpoints with stable data

---

## 21. API Versioning

`Asp.Versioning.Http 10.0.0` provides URL-segment versioning. A versioned route group is created once in `EndpointExtensions.MapEndpoints()`. All endpoints register **relative** routes — the group handles the `api/v{version:apiVersion}` prefix.

### Correct endpoint pattern

```csharp
// CORRECT — relative path
public void MapEndpoint(IEndpointRouteBuilder app)
{
    app.MapPost("your-resources", async (...) => ...);
    // resolves to → /api/v1/your-resources
}

// WRONG — do NOT hardcode the prefix
public void MapEndpoint(IEndpointRouteBuilder app)
{
    app.MapPost("api/v1/your-resources", async (...) => ...);
    // this doubles the prefix → /api/v1/api/v1/your-resources
}
```

### Adding a v2 endpoint

```csharp
// In EndpointExtensions.MapEndpoints(), add a second group
var v2 = app.NewVersionedApi()
    .MapGroup("api/v{version:apiVersion}")
    .HasApiVersion(new ApiVersion(2, 0));

// Register the new v2 endpoint on the v2 group
new MyFeatureV2Endpoint().MapEndpoint(v2);
// v1 endpoints continue registering on v1 — unaffected
```

### Version negotiation

- Default version: `1.0` (`AssumeDefaultVersionWhenUnspecified = true`)
- Response header `api-supported-versions` lists all versions (`ReportApiVersions = true`)
- URL is the ONLY version reader — no query string, no header
- Integration tests and smoke test use `/api/v1/...` URLs — they continue to work unchanged

---

## 22. Inbox Pattern — Idempotent Event Consumers

`ProcessOutboxMessagesJob` is at-least-once by design (it retries on failure). Without the Inbox Pattern, a handler can execute twice for the same message if a crash happens after the handler succeeds but before the outbox row is marked `ProcessedOnUtc`.

### How it works

The `shared.inbox_messages` table records every successful handler execution with a composite PK `(message_id, handler_type)`:

```
shared.inbox_messages
  message_id       uuid       -- outbox message ID
  handler_type     varchar    -- handler's FullName (e.g. "Notifications.EmailHandler")
  processed_at_utc timestamp
```

Before dispatching to a handler, `ProcessOutboxMessagesJob` checks `IInboxService.IsProcessedAsync(messageId, handlerKey)`. If found → skip. After a successful handler call → `MarkProcessedAsync(...)` inserts with `ON CONFLICT DO NOTHING`.

### Residual edge case

If the process crashes AFTER the handler succeeds but BEFORE `MarkProcessedAsync` commits, the next job run will re-dispatch. This window is tiny (milliseconds), but handlers must still be idempotent for it.

### Key design points

- `IInboxService` is registered Scoped, backed by `SharedAuditDbContext`
- `MarkProcessedAsync` uses raw SQL with `ON CONFLICT DO NOTHING` — safe under concurrent job instances
- `handlerKey` is `handler.GetType().FullName!` — if you rename a handler class, old inbox records no longer match and the message will re-dispatch once
- `CleanupOutboxMessagesJob` only purges outbox rows. Inbox cleanup is NOT automated — add a separate job if table growth is a concern

---

## 23. Rate Limiting

Three named policies + a `GlobalLimiter`, all running with **AND semantics** — every request must clear the global IP partition AND its named policy (if one applies). All limits read from `IConfiguration` so test fixtures can override them.

| Policy | Endpoints | Partition key | Config (default) |
|--------|-----------|---------------|------------------|
| `GlobalLimiter` | **every request** | `RemoteIpAddress` | `PermitLimit`=100 / `WindowSeconds`=60s |
| `auth-policy` | `POST /auth/{login,register,refresh,forgot-password,reset-password}` | `email` from body, falls back to IP | `AuthPermitLimit`=10 / `WindowSeconds`=60s |
| `admin-policy` | `GET /admin/{users,items}`, `DELETE /identity/users/{userId}` | `sub` claim, falls back to IP | `AdminPermitLimit`=30 / `WindowSeconds`=60s |
| `export-policy` | `GET /auth/me/export` | `sub` claim, falls back to IP | `ExportPermitLimit`=5 / `ExportWindowSeconds`=3600s |

### Account-partitioned `auth-policy`

`AuthAccountRateLimitKeyMiddleware` is registered in `Program.cs` **immediately before `UseRateLimiter()`** (after `UseAuthentication` + `UseAuthorization`). It runs only for POSTs to `/api/v*/auth/*`, calls `EnableBuffering()`, reads up to 16 KB, delegates to `AuthAccountKeyExtractor.TryExtractEmail` (case-insensitive, trimmed, lowercased), and stores the result on `HttpContext.Items["RateLimitAccountKey"]`. The policy partition key prefers that email and falls back to `RemoteIpAddress` only when no email was extractable. The fallback matters: `auth/refresh` posts a `RefreshTokenCommand` whose DTO carries no `email` field — see gotcha 30.

Partitioning by email closes credential stuffing over rotating source IPs: a distributed attacker gets one bucket per email, not N × `AuthPermitLimit` attempts per minute.

→ `AuthAccountKeyExtractorTests.TryExtractEmail_*` cover the parsing rules in isolation; `AuthAccountRateLimitTests.SameEmail_DifferentForwardedIps_SharesOneRateLimitBucket`, `DifferentEmails_SameForwardedIp_HaveSeparateRateLimitBuckets`, and `RefreshToken_WithoutEmailField_PartitionsByIp_NotBlocked` cover integration behaviour.

### User-partitioned `admin-policy` and `export-policy`

Both partition on the authenticated `sub` claim (with `ClaimTypes.NameIdentifier` as the same-claim-under-different-name fallback, and IP as a defensive last-resort so the partition function can never throw inside the rate-limiter pipeline). Distinct users from the same client IP each get their own bucket, so shared NAT/proxy tenancy cannot exhaust one user's budget for another. `export-policy` uses a separate one-hour window because GDPR exports aggregate every related row of the account — a per-minute cap would still let a compromised token export too freely while the auth-budget sleeps.

→ `AdminAndExportRateLimitTests.ExportUserData_ExceedsExportPolicyLimit_Returns429`, `AdminEndpoint_ExceedsAdminPolicyLimit_Returns429`, `DifferentUsers_HaveSeparateExportBuckets`, `DifferentUsers_HaveSeparateAdminBuckets`.

### `GlobalLimiter`

Set alongside the named policies, so it composes with AND semantics: every named policy AND the global one must pass before a request reaches an endpoint. Even endpoints with no named policy still get the global one. Partitioned on `HttpContext.Connection.RemoteIpAddress`, which is the real client IP only when `UseProductionForwardedHeaders` has a trusted proxy configured — see gotcha 27. Without a trusted proxy every request collapses into one bucket keyed on the proxy's IP (or loopback for direct connections), so the limiter still enforces its `PermitLimit` ceiling globally but loses all per-client isolation — a single attacker behind the proxy can spend the entire budget for everyone else sharing that IP. That's not a bug to fix in this file; both protections are gated on the trusted-proxy configuration that already has its own Production fail-closed contract.

→ `RateLimiterPartitioningTests.SameForwardedClientIp_SharesOneRateLimitBucket`, `DifferentForwardedClientIps_HaveSeparateRateLimitBuckets`.
