# Architecture Misuse Guide

Read this guide when a shortcut appears to bypass a repository boundary or convention.

**What not to do — and why it breaks things.**

Every rule here is enforced by the ArchitectureTests suite. Violations fail CI.
This guide explains the WHY so you understand the rule, not just the constraint.

---

## 1. ❌ Commands with a `UserId` property

```csharp
// WRONG
public sealed record CreateItemCommand(string Name, Guid UserId) : ICommand<CreateItemResponse>;

// RIGHT
public sealed record CreateItemCommand(string Name) : ICommand<CreateItemResponse>;
```

**Why it breaks**: `UserId` in a command is a **security hole**. Any caller can pass any UserId and claim ownership over another user's data. The current user's identity comes from `ICurrentUser` (derived from the JWT token, not from the request body), and is applied automatically by `SaveChangesAsync` on entities implementing `IUserOwned`.

**Test that catches it**: `HandlerDesignTests.Commands_ShouldNotHaveUserIdProperty`

---

## 2. ❌ Public setters on domain entities

```csharp
// WRONG
public sealed class Item : Entity<ItemId>
{
    public string Name { get; set; }        // anyone can mutate this
    public DateTime DeletedAt { get; set; } // bypass soft delete logic
}

// RIGHT
public sealed class Item : Entity<ItemId>
{
    public string Name { get; private set; }
    public DateTime? DeletedAt { get; private set; }

    public void Rename(string newName) { Name = newName; }
    public void Delete() { DeletedAt = DateTime.UtcNow; }
}
```

**Why it breaks**: public setters let any caller bypass the aggregate's business rules. `item.DeletedAt = null` would un-delete an item without going through the domain method that might validate permissions, raise domain events, etc. State transitions must go through aggregate methods.

**Test that catches it**: `DomainPurityTests.DomainEntities_ShouldHaveNoPublicSetters`

---

## 3. ❌ Handlers injecting other handlers

```csharp
// WRONG
internal sealed class RegisterCommandHandler(
    ICommandHandler<SendWelcomeEmailCommand, Success> emailHandler) // ← injecting another handler
{
    public async Task<ErrorOr<RegisterResponse>> Handle(...)
    {
        // ...
        await emailHandler.Handle(new SendWelcomeEmailCommand(...), ct);
    }
}

// RIGHT — raise a domain event, let Outbox deliver it
internal sealed class RegisterCommandHandler(IdentityModuleDbContext dbContext)
{
    public async Task<ErrorOr<RegisterResponse>> Handle(...)
    {
        // ...
        dbContext.OutboxMessages.Add(new OutboxMessage { Type = nameof(UserRegisteredEvent), ... });
        await dbContext.SaveChangesAsync(ct);
    }
}
```

**Why it breaks**: chaining handlers bypasses the decorator pipeline on the inner handler. The inner call skips Logging, Validation, and Audit. It also creates hidden coupling — if the inner handler's signature changes, the outer handler breaks.

**Test that catches it**: `HandlerDesignTests.Handlers_ShouldNotInjectOtherHandlers`

---

## 4. ❌ Business logic in validators

```csharp
// WRONG — validator hitting the database
public sealed class CreateItemCommandValidator : AbstractValidator<CreateItemCommand>
{
    public CreateItemCommandValidator(ExampleModuleDbContext dbContext)
    {
        RuleFor(x => x.Name)
            .MustAsync(async (name, ct) =>
                !await dbContext.Items.AnyAsync(i => i.Name == name, ct))
            .WithMessage("Name already taken");  // ← domain rule, not format validation
    }
}

// RIGHT — format validation only in validators
public sealed class CreateItemCommandValidator : AbstractValidator<CreateItemCommand>
{
    public CreateItemCommandValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(200);
    }
}
// Uniqueness check belongs in the command handler, returning Error.Conflict(...)
```

**Why it breaks**: validators run BEFORE the handler, in a separate pipeline step. Database calls in validators add latency to every request. Business rules (uniqueness, ownership, invariants) belong in the aggregate or the handler, where they have full context.

**Test that catches it**: `HandlerDesignTests.Validators_ShouldOnlyValidateInputFormat_NotDomainRules`

---

## 5. ❌ Endpoints injecting DbContext directly

```csharp
// WRONG
public sealed class GetItemsEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/v1/items", async (ExampleModuleDbContext dbContext) =>  // ← WRONG
        {
            var items = await dbContext.Items.ToListAsync();
            return Results.Ok(items);
        });
    }
}

// RIGHT
public sealed class GetItemsEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/v1/items",
            async (IQueryHandler<GetItemsQuery, PagedResult<ItemSummaryDto>> handler,
                [AsParameters] GetItemsQuery query,
                CancellationToken ct) =>
            {
                var result = await handler.Handle(query, ct);
                return result.Match(Results.Ok, errors => errors.ToProblemDetails());
            });
    }
}
```

**Why it breaks**: direct DbContext in endpoints bypasses the ENTIRE decorator pipeline (Logging, Validation, Audit). There's no structured logging, no FluentValidation, no audit trail for operations that might need one.

**Test that catches it**: `ApiDesignTests.Endpoints_ShouldNotInjectDbContext`

---

## 6. ❌ `IOutboxContext` not registered for a new module

```csharp
// WRONG — AddYourModule() is missing this line
public static IServiceCollection AddYourModule(this IServiceCollection services, IConfiguration config)
{
    services.AddDbContext<YourModuleDbContext>(...);
    // ← missing: services.AddScoped<IOutboxContext>(sp => sp.GetRequiredService<YourModuleDbContext>())
    return services;
}
```

**Why it breaks**: `ProcessOutboxMessagesJob` and `CleanupOutboxMessagesJob` both use `GetServices<IOutboxContext>()` to discover all participating contexts. If your module's context isn't registered as `IOutboxContext`, its outbox messages are NEVER processed. They accumulate silently in the database and the cleanup job never removes them.

**Test that catches it**: `OutboxCompletenessTests.AllIOutboxContextImplementations_ShouldBeRegisteredInDI`

---

## 7. ❌ `ICacheService` registered as Scoped or Transient

```csharp
// WRONG
services.AddScoped<ICacheService, RedisCacheService>();     // Scoped
services.AddTransient<ICacheService, RedisCacheService>();  // Transient

// RIGHT
services.AddSingleton<ICacheService, RedisCacheService>();  // Singleton
```

**Why it breaks**: `IdempotencyKeyMiddleware` resolves `ICacheService` from the root DI scope at middleware construction time. If `ICacheService` is Scoped, the root scope cannot resolve it and throws `InvalidOperationException: Cannot resolve scoped service from root provider`. In some DI configurations this fails silently and you get a new `RedisCacheService` instance per request — meaning idempotency keys are never found.

**Test that catches it**: `RegistrationTests.ICacheService_MustBeRegisteredAsSingleton`

### ❌ Best-effort caching for security or write guarantees

The keyed singleton `ICacheService` (`CacheServiceKeys.BestEffort`) deliberately returns misses/no-ops on failures, with a 500 ms deadline and 30-second breaker. It is appropriate for query caching and legacy response replay, **not authorization, revocation, or transactional idempotency/write guarantees**. A false `ExistsAsync` result from this service is not proof that a token is unrevoked. Identity must not depend on any cache: its scoped PostgreSQL denylist is checked per request and written in the logout transaction. Redis failure cannot affect authentication. The unkeyed raw adapter remains Singleton as the best-effort wrapper's backing implementation, not as a security store.

**Test that catches it**: `RegistrationTests.TokenRevocation_MustBeScoped_AndIdentityMustNotDependOnCache`

---

## 8. ❌ `ICurrentUser` registered as Singleton

```csharp
// WRONG
services.AddSingleton<ICurrentUser, CurrentUserService>(); // reads from HttpContext

// RIGHT
services.AddScoped<ICurrentUser, CurrentUserService>();    // per-request
```

**Why it breaks**: `ICurrentUser` reads `UserId` from `IHttpContextAccessor.HttpContext.User.Claims`. `HttpContext` is per-request. A Singleton `ICurrentUser` would capture the FIRST request's identity and return it for ALL subsequent requests — every user appears as the first user who ever logged in. This is a critical data isolation bug that only manifests under concurrent load.

**Test that catches it**: `RegistrationTests.ICurrentUser_MustBeRegisteredAsScoped`

---

## 9. ❌ Domain events that are classes (not records)

```csharp
// WRONG
public class ItemCreatedDomainEvent : IDomainEvent
{
    public Guid ItemId { get; set; }  // mutable class
    public DateTime OccurredOn { get; set; }
}

// RIGHT
public sealed record ItemCreatedDomainEvent(Guid ItemId) : DomainEvent;
```

**Why it breaks**: the `ConvertDomainEventsToOutboxMessagesInterceptor` serializes domain events to JSON and stores them in the database. If the event is mutated between serialization and storage (or between storage and delivery), the stored JSON and the in-memory object diverge. Records enforce immutability at the language level.

**Test that catches it**: `DomainPurityTests.DomainEvents_ShouldBeRecords`

---

## 10. ❌ Value objects implemented as classes

```csharp
// WRONG
public class ItemId
{
    public Guid Value { get; set; }  // mutable, reference equality
    public ItemId(Guid value) { Value = value; }
}

// RIGHT
public sealed record ItemId(Guid Value)
{
    public static ItemId New() => new(Guid.NewGuid());
    public static ItemId From(Guid value) => new(value);
}
```

**Why it breaks**: value objects must have structural equality (two `ItemId`s with the same `Guid` are equal). Classes use reference equality by default — `new ItemId(Guid.Empty) == new ItemId(Guid.Empty)` is `false`. This breaks dictionary lookups, LINQ `.Contains()`, and EF Core value converter comparisons.

**Test that catches it**: `DomainPurityTests.DomainValueObjects_ShouldBeRecords`

---

## 11. ❌ Renaming a Contracts event type that has queued messages

```csharp
// ORIGINAL — in production with queued outbox messages
public sealed record UserRegisteredEvent(...);

// RENAMED — breaks outbox delivery
public sealed record UserCreatedEvent(...);  // ← different AssemblyQualifiedName
```

**Why it breaks**: `ProcessOutboxMessagesJob` deserializes messages using `Type.GetType(message.Type)` where `message.Type` is `AssemblyQualifiedName`. Renaming or moving the type changes its `AssemblyQualifiedName`. Existing queued messages fail to deserialize and are dead-lettered after 3 retries.

**Fix**: never rename a Contracts event type that might have queued messages. If you must rename:
1. Add a data migration that updates the `Type` column in `outbox_messages`
2. Or keep the old type as an alias and add a new one

---

## 12. ❌ `WithNoArgs checkout` in CI (fetch-depth default)

```yaml
# WRONG — default checkout only fetches the latest commit
- uses: actions/checkout@v4

# RIGHT
- uses: actions/checkout@v4
  with:
    fetch-depth: 0   # GitVersion needs full history
```

**Why it breaks**: GitVersion computes the semantic version by counting commits since the last tag and reading branch merge history. Without full history, it cannot find any tags and produces `0.1.0` for every commit, regardless of what your `GitVersion.yml` says. The failure is silent — CI succeeds but releases all have version `0.1.0`.
