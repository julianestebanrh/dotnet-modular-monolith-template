# Developer Workflow

This guide covers everything from first setup to adding a production feature.

---

## First-Time Setup

### 1. Clone and restore

Install [gitleaks](https://github.com/gitleaks/gitleaks#installing) (`brew install gitleaks`); commits and pushes are blocked without it.

```bash
git clone <repo-url>
cd <project-name>
dotnet restore   # also installs Husky git hooks automatically
```

> If you see `husky: installed` in the output, hooks are active.
> The `CI=true` environment variable skips hook installation in CI pipelines.

### 2. Configure secrets

```bash
# JWT signing key (required — never put this in appsettings.json)
dotnet user-secrets set "JwtSettings:Secret" "your-secret-min-32-chars" --project src/Api

# SMTP (optional — Mailpit already catches dev email; see docs/development/email-templates.md.
# Set these only for real email delivery)
dotnet user-secrets set "SmtpSettings:Host" "smtp.example.com" --project src/Api
dotnet user-secrets set "SmtpSettings:Username" "user@example.com" --project src/Api
dotnet user-secrets set "SmtpSettings:Password" "password" --project src/Api
```

### 3. Run the application

**Option A — with Aspire (recommended)**

```bash
dotnet workload install aspire   # one-time
dotnet run --project src/AppHost
```

Open: `https://localhost:15888` (Aspire dashboard with traces, logs, metrics)

**Option B — with Docker Compose**

```bash
docker compose up -d
dotnet run --project src/Api --launch-profile docker
```

Open:
- API: `http://localhost:5000`
- Scalar docs: `http://localhost:5000/scalar/v1`
- pgAdmin: `http://localhost:5050`
- RedisCommander: `http://localhost:8081`

### 4. Run tests

```bash
dotnet test tests/UnitTests/            # no Docker needed
dotnet test tests/ArchitectureTests/    # no Docker needed
dotnet test tests/IntegrationTests/     # requires Docker running
```

---

## Branch Strategy

```
main      ← stable releases only (via staging merge)
staging   ← release candidates (QA validation)
develop   ← integration branch for features
feature/  ← your daily work
```

### Starting a feature

```bash
git checkout develop
git pull origin develop
git checkout -b feature/your-feature-name
```

### Finishing a feature

```bash
git add .
git commit -m "feat(module): add your feature"   # conventional commit format
git push origin feature/your-feature-name
# Open PR → develop
```

---

## Commit Format

```
type(scope)?: description

type   = feat | fix | refactor | perf | test | docs | chore | ci | build | revert | style
scope  = optional, lowercase, e.g. auth | items | outbox | ci
!      = breaking change
```

Examples:
```bash
feat(auth): add email confirmation endpoint
fix(outbox): handle transient deserialization failures
refactor(identity): extract token rotation to TokenService
test(items): add cursor pagination edge cases
chore: update EF Core to 10.0.8
feat!: remove deprecated /v1/login endpoint
docs: add outbox vs hangfire guide
```

> The pre-push hook runs unit + architecture tests automatically. Fix failures before pushing.

---

## Adding a New Feature (full CQRS slice)

Follow this checklist every time. The `Example` module demonstrates this pattern.

### 1. Domain (if new entity needed)

```csharp
// src/Modules/YourModule/Domain/YourEntity.cs
public sealed class YourEntity : Entity<YourEntityId>, IAuditable, IUserOwned
{
    public string Name { get; private set; } = string.Empty;
    public Guid UserId { get; private set; }          // set by SaveChangesAsync
    public DateTime CreatedAt { get; private set; }   // set by UpdateAuditTimestamps
    public DateTime UpdatedAt { get; private set; }

    private YourEntity() { }  // EF Core

    public static YourEntity Create(string name, Guid userId)
    {
        var entity = new YourEntity { Id = YourEntityId.New(), Name = name, UserId = userId };
        entity.RaiseDomainEvent(new YourEntityCreatedDomainEvent(entity.Id));
        return entity;
    }
}

// src/Modules/YourModule/Domain/ValueObjects/YourEntityId.cs
public sealed record YourEntityId(Guid Value)
{
    public static YourEntityId New() => new(Guid.NewGuid());
    public static YourEntityId From(Guid value) => new(value);
}
```

### 2. Command + Validator

```csharp
// src/Modules/YourModule/Features/CreateYourEntity/CreateYourEntityCommand.cs
public sealed record CreateYourEntityCommand(string Name)
    : ICommand<CreateYourEntityResponse>;
// Audit is DEFAULT-ON. Implement ISkipAudit only if you must opt out.
// Mark sensitive properties (Password, Token, etc.) with [SensitiveData] so the
// audit row redacts them.

// CreateYourEntityCommandValidator.cs
public sealed class CreateYourEntityCommandValidator
    : AbstractValidator<CreateYourEntityCommand>
{
    public CreateYourEntityCommandValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(200);
    }
}
```

### 3. Handler

```csharp
// CreateYourEntityCommandHandler.cs
internal sealed class CreateYourEntityCommandHandler(
    YourModuleDbContext dbContext,
    ICurrentUser currentUser,
    TimeProvider timeProvider) : ICommandHandler<CreateYourEntityCommand, CreateYourEntityResponse>
{
    public async Task<ErrorOr<CreateYourEntityResponse>> Handle(
        CreateYourEntityCommand command, CancellationToken ct)
    {
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        var entity = YourEntity.Create(command.Name, currentUser.UserId, utcNow);
        dbContext.YourEntities.Add(entity);
        await dbContext.SaveChangesAsync(ct);

        return new CreateYourEntityResponse(entity.Id.Value);
    }
}

public sealed record CreateYourEntityResponse(Guid Id);
```

> Use `TimeProvider` (injected) rather than `DateTime.UtcNow` directly — this makes unit tests deterministic. Domain methods receive `DateTime utcNow` as a plain parameter to keep the Domain layer free of infrastructure concerns.

### 4. Endpoint

```csharp
// CreateYourEntityEndpoint.cs
public sealed class CreateYourEntityEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        // Route is RELATIVE — the versioned group adds "api/v{version:apiVersion}/"
        app.MapPost("your-entities",
            async (CreateYourEntityCommand command,
                ICommandHandler<CreateYourEntityCommand, CreateYourEntityResponse> handler,
                CancellationToken ct) =>
            {
                var result = await handler.Handle(command, ct);
                return result.Match(
                    response => Results.Created($"/api/v1/your-entities/{response.Id}", response),
                    errors => errors.ToProblemDetails());
            })
            .RequireAuthorization()
            .WithTags("YourModule");
    }
}
```

Authorization is deny-by-default: an endpoint without `RequireAuthorization(...)` still requires an authenticated user, so state the real requirement (usually a permission, e.g. `RequireAuthorization("your-entities:manage")`). A public endpoint needs `.AllowAnonymous()` **and** an entry in `DenyByDefaultAuthorizationTests.ExpectedAnonymousRoutes`, which keeps the anonymous surface reviewed.

### 5. Register in module

```csharp
// YourModule.cs
services.AddCommandHandler<CreateYourEntityCommand, CreateYourEntityResponse,
    CreateYourEntityCommandHandler>();
services.AddScoped<IValidator<CreateYourEntityCommand>, CreateYourEntityCommandValidator>();
```

### 6. Add migration

```bash
dotnet ef migrations add AddYourEntity \
  --project src/Modules/YourModule \
  --startup-project src/Api \
  --context YourModuleDbContext
```

---

## Adding a New Module

### Checklist

- [ ] Create `src/Modules/YourModule/` folder structure
- [ ] Add `ModularMonolith.YourModule.csproj` (reference Shared.Application, Shared.Infrastructure, Shared.Contracts)
- [ ] Add `AssemblyReference.cs` (empty class for NetArchTest)
- [ ] Add `YourModule.cs` with `AddYourModule(IServiceCollection, IConfiguration)`
- [ ] Add `YourModuleDbContext` inheriting `BaseModuleDbContext` with own schema
- [ ] Register `IOutboxContext` forwarder: `services.AddScoped<IOutboxContext>(sp => sp.GetRequiredService<YourModuleDbContext>())`
- [ ] Add module to `ModularMonolith.slnx`
- [ ] Reference module in `src/Api/ModularMonolith.Api.csproj`
- [ ] Call `AddYourModule()` in `src/Api/Program.cs`
- [ ] Add migration
- [ ] Add `MigrateAsync()` call in `src/Api/Extensions/MigrationExtensions.cs`
- [ ] Add architecture tests for module boundaries

### Directory structure

```
src/Modules/YourModule/
├── YourModule.cs                        ← static class, AddYourModule()
├── AssemblyReference.cs                 ← empty, for NetArchTest
├── ModularMonolith.YourModule.csproj
├── Domain/
│   ├── YourEntity.cs                    ← : Entity<YourEntityId>, IAuditable, IUserOwned
│   ├── ValueObjects/YourEntityId.cs
│   ├── Enums/YourEntityStatus.cs
│   └── Events/YourEntityCreatedDomainEvent.cs  ← internal, not in Contracts
├── Features/
│   └── CreateYourEntity/
│       ├── CreateYourEntityCommand.cs
│       ├── CreateYourEntityCommandValidator.cs
│       ├── CreateYourEntityCommandHandler.cs
│       ├── CreateYourEntityResponse.cs
│       └── CreateYourEntityEndpoint.cs
├── Infrastructure/
│   └── Persistence/
│       ├── YourModuleDbContext.cs
│       ├── Configurations/YourEntityConfiguration.cs
│       └── Migrations/
└── Shared/
    └── YourEntityErrors.cs
```

---

## Adding a Cross-Module Event

When module A needs to notify module B about something:

### 1. Add the event to Shared/Contracts

Apply `[EventTypeName]` immediately — it makes the event rename-safe in the outbox forever.

```csharp
// src/Shared/Contracts/Events/YourEntityCreatedEvent.cs
[EventTypeName("yourmodule.your-entity-created")]   // stable alias — survives class/namespace renames
public sealed record YourEntityCreatedEvent(
    Guid EntityId,
    string Name,
    Guid UserId);
```

### 2. Raise it from the source handler

```csharp
// Domain approach (preferred) — entity raises event in Create(), interceptor serializes it:
entity.RaiseYourEntityCreatedEvent();
```

The interceptor reads `[EventTypeName]` and stores the alias, not the `AssemblyQualifiedName`.

### 3. Add the handler in the consuming module

Apply `[InboxHandlerKey]` to make the deduplication key rename-safe.

```csharp
// src/Modules/TargetModule/EventHandlers/YourEntityCreatedEventHandler.cs
[InboxHandlerKey("targetmodule.your-entity-created.handler")]  // stable key — survives class renames
internal sealed class YourEntityCreatedEventHandler(/* dependencies */)
    : IEventHandler<YourEntityCreatedEvent>
{
    public async Task HandleAsync(YourEntityCreatedEvent evt, CancellationToken ct)
    {
        // react to the event
    }
}
```

### 4. Register the handler

```csharp
// In TargetModule.cs AddTargetModule():
services.AddScoped<IEventHandler<YourEntityCreatedEvent>, YourEntityCreatedEventHandler>();
```

---

## Adding a Cacheable Query

Use this when a query's results are expensive to compute and can be safely served stale for a short window (e.g. admin lists, product catalogs).

### 1. Implement `ICacheableQuery` instead of `IQuery`

```csharp
public sealed record GetProductsQuery(string? Cursor, int PageSize = 20)
    : ICacheableQuery<PagedResult<ProductDto>>
{
    public string CacheKey => $"products:{Cursor ?? "start"}:{PageSize}";
    public TimeSpan CacheDuration => TimeSpan.FromMinutes(5);
}
```

### 2. Register with `AddCachedQueryHandler`

```csharp
// In your module's registration
services.AddCachedQueryHandler<GetProductsQuery, PagedResult<ProductDto>, GetProductsQueryHandler>();
```

This wires the pipeline as **Cache → Logging → Handler**. A cache hit bypasses the handler entirely.

### 3. Invalidate on write (if needed)

```csharp
// In the command handler that mutates the data:
await cache.RemoveAsync($"products:start:{defaultPageSize}", ct);
```

---

## Running the Smoke Test

After deploying, validate the live environment:

```bash
BASE_URL=https://your-deployed-app.com ./scripts/smoke-test.sh
```

The script tests health, full auth flow, and token revocation. Extend `scripts/smoke-test.sh` with your domain-specific endpoints.

---

## Releasing

The repository includes GitHub Actions and Jenkins **reference** pipelines. Releases become automated only after the adopting team configures and enables one for its provider, credentials, environments, and release process. See [API and platform operations](../api-and-platform-operations.md) for that boundary.

| Action | Result |
|--------|--------|
| Push to `develop` | GitHub Actions reference: alpha pre-release (`v1.x.x-alpha.N`) |
| Push to `staging` | GitHub Actions reference: RC pre-release (`v1.x.x-rc.N`) |
| Merge `staging` → `main` | GitHub Actions reference: stable release (`v1.x.x`) |

Version numbers come from your commit history via GitVersion:
- `feat:` → minor version bump
- `fix:` → patch version bump
- `feat!:` or `BREAKING CHANGE` → major version bump
