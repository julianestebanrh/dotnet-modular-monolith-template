using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ModularMonolith.Shared.Infrastructure.Saga.Configurations;

internal sealed class SagaInstanceConfiguration : IEntityTypeConfiguration<SagaInstance>
{
    public void Configure(EntityTypeBuilder<SagaInstance> builder)
    {
        builder.HasKey(x => x.Id);

        builder.Property(x => x.SagaType)
            .IsRequired()
            .HasMaxLength(300);

        builder.Property(x => x.CurrentStep)
            .IsRequired()
            .HasMaxLength(100);

        builder.Property(x => x.Status)
            .IsRequired()
            .HasMaxLength(20)
            .HasConversion<string>();

        builder.Property(x => x.Data)
            .IsRequired()
            .HasColumnType("jsonb");

        builder.Property(x => x.Error)
            .HasMaxLength(2000);

        // PostgreSQL xmin system column — optimistic concurrency token (no extra column in DDL).
        // Npgsql convention: uint + IsRowVersion() maps to the xmin system column automatically.
        builder.Property(x => x.Version)
            .IsRowVersion();  // → NpgsqlPostgresModelFinalizingConvention maps uint+IsRowVersion to xmin

        // Unique constraint: only one running saga per correlation + type pair (SC-03, SC-05)
        builder.HasIndex(x => new { x.SagaType, x.CorrelationId })
            .IsUnique()
            .HasDatabaseName("ux_saga_instances_type_correlation");

        // Supports SagaTimeoutJob scan: status='Running' AND deadline_utc < now
        builder.HasIndex(x => new { x.Status, x.DeadlineUtc })
            .HasDatabaseName("ix_saga_instances_status_deadline");
    }
}
