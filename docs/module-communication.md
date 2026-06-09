# Module Communication

Modules in this architecture communicate in exactly **two ways**. Every other way is wrong.

---

## The Two Allowed Patterns

### Pattern 1 — Async via Outbox (preferred for writes and side effects)

Used when: a module needs to notify another module about something that happened.

```
Source module          Shared/Contracts        Target module
     │                       │                      │
     │  raises domain event  │                      │
     │──────────────────────►│                      │
     │                       │                      │
     │  SaveChangesAsync()   │                      │
     │  interceptor writes   │                      │
     │  OutboxMessage row    │                      │
     │  (same TX as entity)  │                      │
     │                       │                      │
     │              [10 seconds later]              │
     │                       │                      │
     │        ProcessOutboxMessagesJob              │
     │        reads OutboxMessage row               │
     │        dispatches to IEventHandler<T>───────►│
     │                       │                      │
     │                       │   handler runs in    │
     │                       │   the target module  │
```

**Example: Identity → Notifications (welcome email)**

```csharp
// 1. In RegisterCommandHandler (Identity module):
var outboxMessage = new OutboxMessage
{
    Id = Guid.NewGuid(),
    Type = typeof(UserRegisteredEvent).AssemblyQualifiedName!,
    Content = JsonSerializer.Serialize(new UserRegisteredEvent(
        Email: user.Email!,
        UserName: user.UserName!,
        Token: confirmationToken,
        BaseUrl: config["App:BaseUrl"]!)),
    OccurredOnUtc = DateTime.UtcNow
};
_dbContext.OutboxMessages.Add(outboxMessage);
await _dbContext.SaveChangesAsync(ct);

// 2. In Shared/Contracts/Events/UserRegisteredEvent.cs:
public sealed record UserRegisteredEvent(
    string Email,
    string UserName,
    string Token,
    string BaseUrl);

// 3. In UserRegisteredEventHandler (Notifications module):
internal sealed class UserRegisteredEventHandler(IEmailSender emailSender)
    : IEventHandler<UserRegisteredEvent>
{
    public async Task HandleAsync(UserRegisteredEvent evt, CancellationToken ct)
    {
        var confirmationLink = $"{evt.BaseUrl}/auth/confirm-email" +
            $"?email={Uri.EscapeDataString(evt.Email)}" +
            $"&token={Uri.EscapeDataString(evt.Token)}";

        await emailSender.SendAsync(
            evt.Email,
            "Confirm your email",
            $"Hi {evt.UserName}, confirm here: {confirmationLink}",
            ct);
    }
}
```

---

### Pattern 2 — Sync via Public Interface (for reads only)

Used when: one module needs to READ data from another module synchronously, in the same request.

```
Consuming module          Shared/Application         Producing module
      │                         │                         │
      │  IUserManagementService │                         │
      │  (defined here)         │                         │
      │◄────────────────────────│                         │
      │                         │         implements      │
      │                         │◄────────────────────────│
      │                         │                         │
      │  calls GetAllUsersAsync │                         │
      │─────────────────────────────────────────────────►│
      │◄─────────────────────────────────────────────────│
      │  returns List<UserDto>  │                         │
```

**Example: Administration → Identity (list all users)**

```csharp
// 1. In Shared/Application/Ports/IUserManagementService.cs:
public interface IUserManagementService
{
    Task<IReadOnlyList<UserDto>> GetAllUsersAsync(CancellationToken ct = default);
}

// 2. In Identity module — UserManagementService.cs:
internal sealed class UserManagementService(
    UserManager<ApplicationUser> userManager,
    IdentityModuleDbContext dbContext) : IUserManagementService
{
    public async Task<IReadOnlyList<UserDto>> GetAllUsersAsync(CancellationToken ct = default)
    {
        var users = await userManager.Users.AsNoTracking().ToListAsync(ct);

        // 2 queries, no N+1
        var userRoles = await dbContext.UserRoles
            .Join(dbContext.Roles, ur => ur.RoleId, r => r.Id,
                (ur, r) => new { ur.UserId, RoleName = r.Name! })
            .ToListAsync(ct);

        var rolesByUser = userRoles.GroupBy(x => x.UserId)
            .ToDictionary(g => g.Key, g => g.Select(x => x.RoleName).ToList());

        return users.Select(u => new UserDto(
            u.Id, u.Email!, u.UserName!,
            rolesByUser.GetValueOrDefault(u.Id, [])
        )).ToList();
    }
}

// 3. In GetAllUsersQueryHandler (Administration module):
internal sealed class GetAllUsersQueryHandler(IUserManagementService userManagementService)
    : IQueryHandler<GetAllUsersQuery, IReadOnlyList<UserDto>>
{
    public async Task<ErrorOr<IReadOnlyList<UserDto>>> Handle(
        GetAllUsersQuery query, CancellationToken ct)
    {
        var users = await userManagementService.GetAllUsersAsync(ct);
        return users.ToErrorOr();
    }
}
```

---

## Registering a New Cross-Module Interface

When you create `IMyService` in `Shared/Application/Ports/`:

```csharp
// 1. Define in Shared/Application/Ports/IMyService.cs
public interface IMyService
{
    Task<IReadOnlyList<MyDto>> GetSomethingAsync(CancellationToken ct = default);
}

// 2. Implement in the owning module
internal sealed class MyService(...) : IMyService { ... }

// 3. Register in the owning module's AddXxxModule():
services.AddScoped<IMyService, MyService>();

// 4. Inject in the consuming module's handler (no DI registration needed there)
internal sealed class MyHandler(IMyService myService) : IQueryHandler<MyQuery, MyResult>
{ ... }
```

---

## What Is FORBIDDEN

### ❌ Direct DbContext injection across modules

```csharp
// WRONG — Administration injecting Example's DbContext
internal sealed class GetAllItemsQueryHandler(ExampleModuleDbContext dbContext) { ... }

// WHY: breaks module boundaries; Administration now depends on Example's internal types
// FIX: expose IItemAdminService from Example, inject that interface
```

### ❌ Calling another module's handler directly

```csharp
// WRONG — Identity handler calling Example's handler
internal sealed class RegisterCommandHandler(
    ICommandHandler<CreateItemCommand, CreateItemResponse> itemHandler) // ← FORBIDDEN
{ ... }

// WHY: bypasses the decorator pipeline; creates hidden coupling
// FIX: raise a domain event and let Example react asynchronously
```

### ❌ Joining across schemas in EF

```csharp
// WRONG — joining identity and example schemas
var result = from u in identityDbContext.Users
             join i in exampleDbContext.Items on u.Id equals i.UserId
             select ...;

// WHY: creates invisible coupling between modules; schema renames break silently
// FIX: use two separate queries and join in memory, or expose a cross-module interface
```

### ❌ Sharing domain types between modules

```csharp
// WRONG — Notifications importing Example's domain type
using ModularMonolith.Modules.Example.Domain;  // ← FORBIDDEN in another module

// WHY: tight coupling; if Example changes Item, Notifications breaks
// FIX: put shared data in Shared/Contracts (records only, no logic)
```

### ❌ Putting business logic in Shared/Contracts

```csharp
// WRONG — event with a method
public sealed record UserRegisteredEvent(string Email)
{
    public string GetConfirmationLink(string baseUrl) => ...; // ← FORBIDDEN
}

// WHY: events are data, not behavior; handlers decide what to do with the data
// FIX: move the link-building logic to the handler in Notifications
```

---

## Decision Guide: Which Pattern to Use?

| Scenario | Pattern | Reason |
|----------|---------|--------|
| Module A writes something, Module B needs to react | **Outbox (async)** | Decoupled, transactional guarantee |
| Module A needs data from Module B in the same request | **Interface (sync)** | Latency matters, no side effects |
| Module A needs to WRITE to Module B's data | **Forbidden** | Modules own their own data |
| Module A needs to notify multiple modules | **Outbox (async)** | Each module registers its own `IEventHandler<T>` |
| Admin needs to read ALL data across user boundaries | **Interface (sync)** + `IgnoreQueryFilters` in owner module | Owner module controls bypass |
