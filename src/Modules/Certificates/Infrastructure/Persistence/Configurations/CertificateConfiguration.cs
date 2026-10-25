using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ModularMonolith.Modules.Certificates.Domain;

namespace ModularMonolith.Modules.Certificates.Infrastructure.Persistence.Configurations;

internal sealed class CertificateConfiguration : IEntityTypeConfiguration<Certificate>
{
    public void Configure(EntityTypeBuilder<Certificate> builder)
    {
        builder.ToTable("certificates");
        builder.HasKey(certificate => certificate.Id);
        builder.Property(certificate => certificate.Id).ValueGeneratedNever();
        builder.Property(certificate => certificate.UserId).IsRequired();
        builder.Property(certificate => certificate.RecipientName).HasMaxLength(200).IsRequired();
        builder.Property(certificate => certificate.Title).HasMaxLength(200).IsRequired();
        builder.Property(certificate => certificate.RequesterEmail).HasMaxLength(320).IsRequired();
        builder.Property(certificate => certificate.Status).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(certificate => certificate.FileId);
        builder.Property(certificate => certificate.CreatedAt).IsRequired();
        builder.Property(certificate => certificate.UpdatedAt).IsRequired();
        builder.HasIndex(certificate => certificate.UserId);
    }
}
