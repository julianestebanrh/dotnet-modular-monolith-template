using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ModularMonolith.Modules.Identity.Domain;

namespace ModularMonolith.Modules.Identity.Infrastructure.Persistence.Configurations;

internal sealed class RevokedAccessTokenConfiguration : IEntityTypeConfiguration<RevokedAccessToken>
{
    public void Configure(EntityTypeBuilder<RevokedAccessToken> builder)
    {
        builder.ToTable("revoked_access_tokens", "identity");
        builder.HasKey(t => t.Jti).HasName("pk_revoked_access_tokens");
        builder.Property(t => t.Jti).HasMaxLength(36).IsRequired();
        builder.Property(t => t.ExpiresAtUtc).IsRequired();
        builder.Property(t => t.RevokedAtUtc).IsRequired();
        builder.HasIndex(t => t.ExpiresAtUtc);
        // No user isolation or soft-delete filter: every request must see every revocation.
    }
}
