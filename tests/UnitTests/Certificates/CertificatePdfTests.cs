using ErrorOr;
using ModularMonolith.Modules.Certificates.Domain;
using ModularMonolith.Modules.Certificates.Pdf;
using ModularMonolith.Shared.Application.Ports;

namespace ModularMonolith.UnitTests.Certificates;

public sealed class CertificatePdfTests
{
    [Fact]
    public async Task Provider_ReadsSnapshotWithoutCallerOrTracking_AndIsIdempotent()
    {
        await using var db = CertificateHandlerTests.Context(new CertificateHandlerTests.CaptureSave());
        var certificate = Certificate.Request(Guid.NewGuid(), "Ada Lovelace", "Achievement", "owner@example.com").Value;
        db.Certificates = CertificateHandlerTests.QuerySet([certificate]);
        var provider = new CertificatePdfModelProvider(db);
        var request = new PdfModelRequest("certificate", certificate.Id.ToString(), $"certificate:{certificate.Id}");

        var first = await provider.GetModelAsync(request, CancellationToken.None);
        var second = await provider.GetModelAsync(request, CancellationToken.None);

        first.IsError.Should().BeFalse();
        first.Value.Should().Be(new CertificateModel("Ada Lovelace", "Achievement", certificate.CreatedAt.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)));
        second.Value.Should().Be(first.Value);
        provider.TemplateKey.Should().Be("certificate");
        db.ChangeTracker.Entries().Should().BeEmpty();
    }

    [Theory]
    [InlineData("certificate", "missing", "certificate:missing")]
    [InlineData("other", "existing", "valid")]
    [InlineData("certificate", "existing", "wrong-key")]
    [InlineData("certificate", "unknown", "valid")]
    public async Task Provider_RejectsUnknownOrUnscopedReferences(string ownerType, string ownerId, string key)
    {
        await using var db = CertificateHandlerTests.Context(new CertificateHandlerTests.CaptureSave());
        var certificate = Certificate.Request(Guid.NewGuid(), "Ada", "Achievement", "owner@example.com").Value;
        db.Certificates = CertificateHandlerTests.QuerySet([certificate]);
        var id = ownerId == "existing" ? certificate.Id.ToString() : ownerId == "unknown" ? Guid.NewGuid().ToString() : ownerId;
        var request = new PdfModelRequest(ownerType, id, key == "valid" ? $"certificate:{id}" : key);

        var result = await new CertificatePdfModelProvider(db).GetModelAsync(request, CancellationToken.None);

        result.Errors.Should().ContainSingle().Which.Should().Be(Error.NotFound("Certificates.NotFound", "Certificate not found."));
        db.ChangeTracker.Entries().Should().BeEmpty();
    }

    [Fact]
    public void Template_UsesRegisteredModelAndEscapedLiquidWithoutExternalAssets()
    {
        var template = new CertificatePdfTemplate();
        template.OwnerModule.Should().Be("certificates");
        template.Key.Should().Be("certificate");
        template.Version.Should().Be(1);
        template.ModelType.Should().Be<CertificateModel>();
        template.Assets.Should().BeEmpty();
        template.HtmlSource.Should().Contain("{{ Model.RecipientName }}").And.Contain("{{ Model.Title }}")
            .And.Contain("{{ Model.IssuedOn }}").And.NotContain("http:").And.NotContain("https:").And.NotContain("| raw");
    }
}
