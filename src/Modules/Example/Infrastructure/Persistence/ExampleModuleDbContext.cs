using Microsoft.EntityFrameworkCore;
using ModularMonolith.Modules.Example.Domain;
using ModularMonolith.Shared.Application.Ports;
using ModularMonolith.Shared.Domain;
using ModularMonolith.Shared.Infrastructure.Outbox;
using ModularMonolith.Shared.Infrastructure.Idempotency;

namespace ModularMonolith.Modules.Example.Infrastructure.Persistence;

/// <summary>
/// Example module DbContext.
/// Inherits BaseModuleDbContext which provides IOutboxContext and audit timestamp logic.
///
/// User isolation is enforced via a named query filter ("UserIsolation") that can be
/// bypassed independently from the soft-delete filter.
///
/// Admin bypass example (cross-user reads):
///   Items.IgnoreQueryFilters(["UserIsolation"])
///       .Where(i => i.DeletedAt == null) ...
/// </summary>
public sealed class ExampleModuleDbContext(
    DbContextOptions<ExampleModuleDbContext> options,
    ICurrentUser currentUser,
    TimeProvider? timeProvider = null) : BaseModuleDbContext(options, timeProvider)
{
    private Guid CurrentUserId => currentUser.UserId;

    public DbSet<Item> Items { get; set; } = null!;
    public DbSet<IdempotencyEntry> IdempotencyEntries { get; set; } = null!;

    public override async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        SetUserOwnership();
        return await base.SaveChangesAsync(cancellationToken);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema("example");
        base.OnModelCreating(modelBuilder);

        // Named filter — independently bypassable via IgnoreQueryFilters(["UserIsolation"])
        modelBuilder.Entity<Item>()
            .HasQueryFilter("UserIsolation", i => i.UserId == CurrentUserId);
        modelBuilder.Entity<IdempotencyEntry>()
            .HasQueryFilter("UserIsolation", entry => entry.UserId == CurrentUserId);
    }

    private void SetUserOwnership()
    {
        var addedEntries = ChangeTracker.Entries<IUserOwned>()
            .Where(e => e.State == EntityState.Added)
            .ToList();

        if (addedEntries.Count == 0) return;

        var userId = currentUser.UserId;
        if (userId == Guid.Empty)
            throw new InvalidOperationException(
                "Cannot persist user-owned entities without an authenticated user context.");

        foreach (var entry in addedEntries)
            entry.Property(nameof(IUserOwned.UserId)).CurrentValue = userId;
    }
}
