using Microsoft.EntityFrameworkCore;
using ModularMonolith.Modules.Files.Domain;
using ModularMonolith.Shared.Infrastructure.Outbox;

namespace ModularMonolith.Modules.Files.Infrastructure.Persistence;

public sealed class FilesModuleDbContext(DbContextOptions<FilesModuleDbContext> options) : BaseModuleDbContext(options)
{
    public DbSet<FileRecord> FileRecords { get; set; } = null!;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema("files");
        base.OnModelCreating(modelBuilder);
    }
}
