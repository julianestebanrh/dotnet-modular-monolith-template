using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ModularMonolith.Modules.Example.Domain;
using ModularMonolith.Modules.Example.Domain.ValueObjects;

namespace ModularMonolith.Modules.Example.Infrastructure.Persistence.Configurations;

internal sealed class ItemConfiguration : IEntityTypeConfiguration<Item>
{
    public void Configure(EntityTypeBuilder<Item> builder)
    {
        builder.ToTable("items");

        builder.HasKey(i => i.Id);

        builder.Property(i => i.Id)
            .HasConversion(ItemId.Converter);

        builder.Property(i => i.Name)
            .HasMaxLength(200)
            .IsRequired();

        builder.Property(i => i.Status)
            .HasConversion<string>()
            .HasMaxLength(20)
            .IsRequired();

        builder.Property(i => i.UserId).IsRequired();

        builder.Property(i => i.CreatedAt).IsRequired();
        builder.Property(i => i.UpdatedAt).IsRequired();
        builder.Property(i => i.DeletedAt);

        // Indexes for efficient user-scoped queries and cursor pagination
        builder.HasIndex(i => i.UserId);
        builder.HasIndex(i => i.CreatedAt);

        // SoftDelete query filter — independently bypassable via IgnoreQueryFilters(["SoftDelete"])
        builder.HasQueryFilter("SoftDelete", i => i.DeletedAt == null);
    }
}
