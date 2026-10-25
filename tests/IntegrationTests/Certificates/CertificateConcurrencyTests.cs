using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModularMonolith.IntegrationTests.Infrastructure;
using ModularMonolith.Modules.Certificates.Domain;
using ModularMonolith.Modules.Certificates.Infrastructure.Persistence;

namespace ModularMonolith.IntegrationTests.Certificates;

[Collection("Integration")]
public sealed class CertificateConcurrencyTests(IntegrationTestFixture fixture)
{
    [Fact]
    public async Task CompletingTheSameCertificateFromTwoContexts_RejectsTheSecondWriter()
    {
        var now = TimeProvider.System.GetUtcNow().UtcDateTime;
        var certificate = Certificate.Request(Guid.NewGuid(), "Ada", "Achievement", "owner@example.com").Value;
        using (var seed = fixture.CreateScope())
        {
            var seedDb = seed.ServiceProvider.GetRequiredService<CertificatesModuleDbContext>();
            seedDb.Certificates.Add(certificate);
            await seedDb.SaveChangesAsync();
        }

        using var first = fixture.CreateScope();
        using var second = fixture.CreateScope();
        var firstDb = first.ServiceProvider.GetRequiredService<CertificatesModuleDbContext>();
        var secondDb = second.ServiceProvider.GetRequiredService<CertificatesModuleDbContext>();
        var a = await firstDb.Certificates.IgnoreQueryFilters(["UserIsolation"]).SingleAsync(c => c.Id == certificate.Id);
        var b = await secondDb.Certificates.IgnoreQueryFilters(["UserIsolation"]).SingleAsync(c => c.Id == certificate.Id);
        a.MarkReady(Guid.NewGuid(), now).IsError.Should().BeFalse();
        b.MarkReady(Guid.NewGuid(), now).IsError.Should().BeFalse();
        await firstDb.SaveChangesAsync();

        var act = () => secondDb.SaveChangesAsync();

        await act.Should().ThrowAsync<DbUpdateConcurrencyException>();
    }
}
