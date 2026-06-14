using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ModularMonolith.Shared.Infrastructure.Inbox;

public sealed class InboxMessageConfiguration : IEntityTypeConfiguration<InboxMessage>
{
    public void Configure(EntityTypeBuilder<InboxMessage> builder)
    {
        builder.ToTable("inbox_messages");

        builder.HasKey(m => new { m.MessageId, m.HandlerType });

        builder.Property(m => m.MessageId)
            .IsRequired();

        builder.Property(m => m.HandlerType)
            .HasMaxLength(500)
            .IsRequired();

        builder.Property(m => m.ProcessedAtUtc)
            .IsRequired();

        builder.HasIndex(m => m.ProcessedAtUtc)
            .HasDatabaseName("ix_inbox_messages_processed_at_utc");
    }
}
