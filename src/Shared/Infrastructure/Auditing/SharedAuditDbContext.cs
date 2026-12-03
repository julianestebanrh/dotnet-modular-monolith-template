using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using ModularMonolith.Shared.Infrastructure.Inbox;

namespace ModularMonolith.Shared.Infrastructure.Auditing;

public sealed class SharedAuditDbContext(DbContextOptions<SharedAuditDbContext> options)
    : DbContext(options), IDataProtectionKeyContext
{
    public DbSet<AuditLog> AuditLogs { get; set; } = null!;
    public DbSet<InboxMessage> InboxMessages { get; set; } = null!;
    public DbSet<DataProtectionKey> DataProtectionKeys { get; set; } = null!;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema("shared");
        modelBuilder.ApplyConfiguration(new AuditLogConfiguration());
        modelBuilder.ApplyConfiguration(new InboxMessageConfiguration());
        modelBuilder.ApplyConfiguration(new DataProtectionKeyConfiguration());
    }
}
