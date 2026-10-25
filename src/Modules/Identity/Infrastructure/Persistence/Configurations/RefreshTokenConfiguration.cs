using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using ModularMonolith.Modules.Identity.Domain;
using ModularMonolith.Modules.Identity.Domain.ValueObjects;

namespace ModularMonolith.Modules.Identity.Infrastructure.Persistence.Configurations;

internal sealed class RefreshTokenConfiguration : IEntityTypeConfiguration<RefreshToken>
{
    public void Configure(EntityTypeBuilder<RefreshToken> builder)
    {
        builder.ToTable("refresh_tokens", "identity");

        builder.HasKey(t => t.Id);

        builder.Property(t => t.Id)
            .HasConversion(new ValueConverter<RefreshTokenId, Guid>(
                id => id.Value,
                value => RefreshTokenId.From(value)));

        builder.Property(t => t.Token)
            .HasMaxLength(512)
            .IsRequired();

        builder.Property(t => t.UserId)
            .IsRequired();

        builder.Property(t => t.ExpiresAt)
            .IsRequired();

        builder.Property(t => t.RevokedAt);

        // Npgsql maps uint row versions to PostgreSQL's existing xmin system column. It serializes
        // concurrent rotations of one token: the losing writer fails instead of issuing a second successor.
        builder.Property<uint>("xmin").IsRowVersion();

        // Unique index for token lookup
        builder.HasIndex(t => t.Token)
            .IsUnique()
            .HasDatabaseName("ix_refresh_tokens_token");

        // Index for revoke-all on logout
        builder.HasIndex(t => t.UserId)
            .HasDatabaseName("ix_refresh_tokens_user_id");

        builder.HasOne<ApplicationUser>()
            .WithMany()
            .HasForeignKey(t => t.UserId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
