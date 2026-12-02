using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ModularMonolith.Shared.Infrastructure.Idempotency;

namespace ModularMonolith.Modules.Example.Infrastructure.Persistence.Configurations;

internal sealed class IdempotencyEntryConfiguration : IEntityTypeConfiguration<IdempotencyEntry>
{
    public void Configure(EntityTypeBuilder<IdempotencyEntry> builder)
    {
        builder.ToTable("idempotency_entries", "example");
        builder.HasKey(entry => new { entry.UserId, entry.Operation, entry.Key });
        builder.Property(entry => entry.Operation).HasMaxLength(200).IsRequired();
        builder.Property(entry => entry.Key).HasMaxLength(36).IsRequired();
        builder.Property(entry => entry.Fingerprint).HasMaxLength(64).IsRequired();
        builder.Property(entry => entry.StatusCode).IsRequired();
        // Text, not jsonb: preserve the exact serialized representation rather than canonicalizing JSON.
        builder.Property(entry => entry.Body).HasColumnType("text").IsRequired();
        builder.Property(entry => entry.ContentType).HasMaxLength(200).IsRequired();
        builder.Property(entry => entry.Location).HasMaxLength(2048);
        builder.Property(entry => entry.CreatedAt).IsRequired();
    }
}
