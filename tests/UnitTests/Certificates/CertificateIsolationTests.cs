using ModularMonolith.Modules.Certificates.Domain;

namespace ModularMonolith.UnitTests.Certificates;

public sealed class CertificateIsolationTests
{
    [Fact]
    public async Task Model_DeclaresNamedUserIsolationFilter()
    {
        await using var db = CertificateHandlerTests.Context(new CertificateHandlerTests.CaptureSave());

        var filters = db.Model.FindEntityType(typeof(Certificate))!.GetDeclaredQueryFilters();

        filters.Should().ContainSingle(f => f.Key == "UserIsolation");
    }
}
