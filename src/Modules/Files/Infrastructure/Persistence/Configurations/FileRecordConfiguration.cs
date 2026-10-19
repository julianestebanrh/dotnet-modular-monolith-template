using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ModularMonolith.Modules.Files.Domain;
using ModularMonolith.Modules.Files.Domain.ValueObjects;

namespace ModularMonolith.Modules.Files.Infrastructure.Persistence.Configurations;

internal sealed class FileRecordConfiguration : IEntityTypeConfiguration<FileRecord>
{
    public void Configure(EntityTypeBuilder<FileRecord> builder)
    {
        builder.ToTable("file_records");
        builder.HasKey(f => f.Id);
        builder.Property(f => f.Id).HasConversion(FileId.Converter);
        builder.Property(f => f.OwnerModule).HasMaxLength(100).IsRequired();
        builder.Property(f => f.OwnerType).HasMaxLength(100).IsRequired();
        builder.Property(f => f.OwnerId).HasMaxLength(128).IsRequired();
        builder.Property(f => f.StorageProvider).HasMaxLength(100);
        builder.Property(f => f.StorageKey).HasMaxLength(1024);
        builder.Property(f => f.ContentType).HasMaxLength(200);
        builder.Property(f => f.Size).IsRequired();
        builder.Property(f => f.Sha256).HasMaxLength(64);
        builder.Property(f => f.TemplateKey).HasMaxLength(200);
        builder.Property(f => f.TemplateVersion).HasMaxLength(100);
        builder.Property(f => f.Status).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(f => f.SafeError).HasMaxLength(500);
        builder.Property(f => f.IdempotencyKey).HasMaxLength(200).IsRequired();
        builder.Property(f => f.CreatedAt).IsRequired();
        builder.Property(f => f.UpdatedAt).IsRequired();
        // Npgsql maps uint row versions to PostgreSQL's existing xmin system column.
        builder.Property<uint>("xmin").IsRowVersion();
        builder.HasIndex(f => new { f.OwnerModule, f.IdempotencyKey })
            .IsUnique().HasDatabaseName("ux_file_records_owner_module_idempotency_key");
        builder.HasIndex(f => new { f.OwnerModule, f.OwnerType, f.OwnerId })
            .HasDatabaseName("ix_file_records_owner");
    }
}
