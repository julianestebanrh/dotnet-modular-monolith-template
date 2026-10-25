using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using ModularMonolith.Shared.Domain;
using ModularMonolith.Shared.Infrastructure.Outbox.Configurations;

namespace ModularMonolith.Shared.Infrastructure.Outbox;

/// <summary>
/// Base class for module DbContexts that inherit the Outbox for free.
/// Implements IOutboxContext via DbContext inheritance.
///
/// Identity module CANNOT extend this — it must extend IdentityDbContext.
/// Identity implements IOutboxContext directly instead.
/// See CLAUDE.md Section 1.
/// </summary>
public abstract class BaseModuleDbContext : DbContext, IOutboxContext
{
    private readonly SaveChangesInterceptor? _interceptor;
    private readonly TimeProvider _timeProvider;

    protected BaseModuleDbContext(DbContextOptions options, TimeProvider? timeProvider = null) : base(options)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    protected BaseModuleDbContext(DbContextOptions options, SaveChangesInterceptor interceptor, TimeProvider? timeProvider = null)
        : base(options)
    {
        _interceptor = interceptor;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public DbSet<OutboxMessage> OutboxMessages { get; set; } = null!;

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        if (_interceptor is not null)
            optionsBuilder.AddInterceptors(_interceptor);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.ApplyConfigurationsFromAssembly(GetType().Assembly);
        modelBuilder.ApplyConfiguration(new OutboxMessageConfiguration());
    }

    public override async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        UpdateAuditTimestamps();
        return await base.SaveChangesAsync(cancellationToken);
    }

    private void UpdateAuditTimestamps()
    {
        // EF Core CurrentValue bypasses the C# private setter — correct pattern for
        // infrastructure setting audit fields without exposing public mutation on the entity.
        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        foreach (var entry in ChangeTracker.Entries<IAuditable>())
        {
            if (entry.State == EntityState.Added)
                entry.Property(nameof(IAuditable.CreatedAt)).CurrentValue = utcNow;

            if (entry.State is EntityState.Added or EntityState.Modified)
                entry.Property(nameof(IAuditable.UpdatedAt)).CurrentValue = utcNow;
        }
    }
}
