using Microsoft.EntityFrameworkCore;

namespace ModularMonolith.Shared.Infrastructure.Auditing;

public sealed class SharedAuditDbContext(DbContextOptions<SharedAuditDbContext> options)
    : DbContext(options)
{
    public DbSet<AuditLog> AuditLogs { get; set; } = null!;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema("shared");
        modelBuilder.ApplyConfiguration(new AuditLogConfiguration());
    }
}
