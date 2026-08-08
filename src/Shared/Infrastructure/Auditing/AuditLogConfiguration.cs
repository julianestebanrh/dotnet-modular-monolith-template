using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ModularMonolith.Shared.Infrastructure.Auditing;

public sealed class AuditLogConfiguration : IEntityTypeConfiguration<AuditLog>
{
    public void Configure(EntityTypeBuilder<AuditLog> builder)
    {
        builder.ToTable("audit_logs");

        builder.HasKey(a => a.Id);

        builder.Property(a => a.Action)
            .HasMaxLength(200)
            .IsRequired();

        builder.Property(a => a.EntityType)
            .HasMaxLength(200)
            .IsRequired();

        builder.Property(a => a.EntityId)
            .HasMaxLength(100)
            .IsRequired();

        builder.Property(a => a.UserId)
            .HasMaxLength(100);

        builder.Property(a => a.Data)
            .HasColumnType("jsonb");

        builder.Property(a => a.Outcome)
            .HasMaxLength(20)
            .IsRequired()
            .HasDefaultValue("success");

        builder.Property(a => a.OccurredAt)
            .IsRequired();

        builder.HasIndex(a => new { a.EntityType, a.EntityId })
            .HasDatabaseName("ix_audit_logs_entity");

        builder.HasIndex(a => a.OccurredAt)
            .HasDatabaseName("ix_audit_logs_occurred_at");
    }
}
