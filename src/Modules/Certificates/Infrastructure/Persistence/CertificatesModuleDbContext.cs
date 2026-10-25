using Microsoft.EntityFrameworkCore;
using ModularMonolith.Modules.Certificates.Domain;
using ModularMonolith.Shared.Infrastructure.Outbox;

namespace ModularMonolith.Modules.Certificates.Infrastructure.Persistence;

public sealed class CertificatesModuleDbContext(
    DbContextOptions<CertificatesModuleDbContext> options,
    TimeProvider? timeProvider = null) : BaseModuleDbContext(options, timeProvider)
{
    public DbSet<Certificate> Certificates { get; set; } = null!;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema("certificates");
        base.OnModelCreating(modelBuilder);
    }
}
