using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ModularMonolith.Shared.Infrastructure.Outbox.Configurations;

public sealed class OutboxMessageConfiguration : IEntityTypeConfiguration<OutboxMessage>
{
    public void Configure(EntityTypeBuilder<OutboxMessage> builder)
    {
        builder.ToTable("outbox_messages");

        builder.HasKey(m => m.Id);

        builder.Property(m => m.Type)
            .HasMaxLength(500)
            .IsRequired();

        builder.Property(m => m.Content)
            .HasColumnType("jsonb")
            .IsRequired();

        builder.Property(m => m.OccurredOnUtc).IsRequired();

        // W3C traceparent is 55 characters; the margin admits future versions of the format.
        builder.Property(m => m.TraceParent).HasMaxLength(128);

        builder.HasIndex(m => m.ProcessedOnUtc)
            .HasFilter("processed_on_utc IS NULL")
            .HasDatabaseName("ix_outbox_unprocessed");

        builder.HasIndex(m => m.DeadLetteredOnUtc)
            .HasFilter("dead_lettered_on_utc IS NOT NULL")
            .HasDatabaseName("ix_outbox_dead_lettered");
    }
}
