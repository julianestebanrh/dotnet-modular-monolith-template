using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ModularMonolith.Shared.Infrastructure.Saga.Configurations;

internal sealed class SagaOutboxMessageConfiguration : IEntityTypeConfiguration<SagaOutboxMessage>
{
    public void Configure(EntityTypeBuilder<SagaOutboxMessage> builder)
    {
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Type)
            .IsRequired()
            .HasMaxLength(300);

        builder.Property(x => x.Content)
            .IsRequired()
            .HasColumnType("jsonb");

        builder.Property(x => x.Error)
            .HasMaxLength(4000);

        // Partial index for fast FIFO scan of pending messages (matches ProcessSagaOutboxJob query)
        builder.HasIndex(x => x.OccurredOnUtc)
            .HasFilter("processed_on_utc IS NULL")
            .HasDatabaseName("ix_saga_outbox_unprocessed");
    }
}
