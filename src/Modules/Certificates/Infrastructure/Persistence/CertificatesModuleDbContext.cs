using Microsoft.EntityFrameworkCore;
using ModularMonolith.Modules.Certificates.Domain;
using ModularMonolith.Shared.Application.Ports;
using ModularMonolith.Shared.Infrastructure.Outbox;

namespace ModularMonolith.Modules.Certificates.Infrastructure.Persistence;

/// <summary>
/// Certificates are visible only to their owner through the named "UserIsolation" filter.
/// With no caller (design time, Outbox or Hangfire scopes) the filter matches nothing, so
/// background consumers must opt out explicitly: <c>IgnoreQueryFilters(["UserIsolation"])</c>.
/// </summary>
public sealed class CertificatesModuleDbContext(
    DbContextOptions<CertificatesModuleDbContext> options,
    TimeProvider? timeProvider = null,
    ICurrentUser? currentUser = null) : BaseModuleDbContext(options, timeProvider)
{
    private Guid CurrentUserId => currentUser?.UserId ?? Guid.Empty;

    public DbSet<Certificate> Certificates { get; set; } = null!;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema("certificates");
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<Certificate>()
            .HasQueryFilter("UserIsolation", c => c.UserId == CurrentUserId);
    }
}
