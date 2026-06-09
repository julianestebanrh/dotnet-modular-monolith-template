# Developer Workflow

This guide covers everything from first setup to adding a production feature.

---

## First-Time Setup

### 1. Clone and restore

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

# SMTP (optional — only needed if you want real email delivery in dev)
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
    : ICommand<CreateYourEntityResponse>, IAuditableCommand;   // IAuditableCommand = audit log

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
    ICurrentUser currentUser) : ICommandHandler<CreateYourEntityCommand, CreateYourEntityResponse>
{
    public async Task<ErrorOr<CreateYourEntityResponse>> Handle(
        CreateYourEntityCommand command, CancellationToken ct)
    {
        var entity = YourEntity.Create(command.Name, currentUser.UserId);
        dbContext.YourEntities.Add(entity);
        await dbContext.SaveChangesAsync(ct);

        return new CreateYourEntityResponse(entity.Id.Value);
    }
}

public sealed record CreateYourEntityResponse(Guid Id);
```

### 4. Endpoint

```csharp
// CreateYourEntityEndpoint.cs
public sealed class CreateYourEntityEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("api/v1/your-entities",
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

```csharp
// src/Shared/Contracts/Events/YourEntityCreatedEvent.cs
public sealed record YourEntityCreatedEvent(
    Guid EntityId,
    string Name,
    Guid UserId);
```

### 2. Raise it from the source handler

```csharp
// In YourModuleDbContext or handler, write to OutboxMessages directly:
dbContext.OutboxMessages.Add(new OutboxMessage
{
    Id = Guid.NewGuid(),
    Type = typeof(YourEntityCreatedEvent).AssemblyQualifiedName!,
    Content = JsonSerializer.Serialize(new YourEntityCreatedEvent(entity.Id.Value, entity.Name, entity.UserId)),
    OccurredOnUtc = DateTime.UtcNow
});
```

### 3. Add the handler in the consuming module

```csharp
// src/Modules/TargetModule/EventHandlers/YourEntityCreatedEventHandler.cs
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

## Running the Smoke Test

After deploying, validate the live environment:

```bash
BASE_URL=https://your-deployed-app.com ./scripts/smoke-test.sh
```

The script tests health, full auth flow, and token revocation. Extend `scripts/smoke-test.sh` with your domain-specific endpoints.

---

## Releasing

Releases are fully automated via CI/CD. You don't create releases manually.

| Action | Result |
|--------|--------|
| Push to `develop` | Alpha pre-release created (`v1.x.x-alpha.N`) |
| Push to `staging` | RC pre-release created (`v1.x.x-rc.N`) |
| Merge `staging` → `main` | Stable release created (`v1.x.x`) |

Version numbers come from your commit history via GitVersion:
- `feat:` → minor version bump
- `fix:` → patch version bump
- `feat!:` or `BREAKING CHANGE` → major version bump
