using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ModularMonolith.Shared.Infrastructure.Auditing;
using ModularMonolith.Shared.Infrastructure.Extensions;

namespace ModularMonolith.IntegrationTests.Infrastructure;

[Collection("Integration")]
public sealed class DataProtectionKeyRingTests(IntegrationTestFixture fixture)
{
    [Fact]
    public async Task Protect_AfterStartup_PersistsKeyInSharedSchema()
    {
        var protector = fixture.Factory.Services.GetRequiredService<IDataProtectionProvider>()
            .CreateProtector($"persistence-test-{Guid.NewGuid():N}");

        protector.Protect($"payload-{Guid.NewGuid():N}");

        using var scope = fixture.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SharedAuditDbContext>();
        var count = await db.Database.SqlQuery<int>(
            $"SELECT count(*)::integer AS \"Value\" FROM shared.data_protection_keys").SingleAsync();

        count.Should().BeGreaterThan(0);
        (await db.Database.GetPendingMigrationsAsync()).Should().BeEmpty();
    }

    [Fact]
    public void Unprotect_WithIndependentProviderOverSameDatabase_Succeeds()
    {
        var purpose = $"restart-test-{Guid.NewGuid():N}";
        var payload = $"payload-{Guid.NewGuid():N}";
        var protector = fixture.Factory.Services.GetRequiredService<IDataProtectionProvider>()
            .CreateProtector(purpose);
        var protectedPayload = protector.Protect(payload);

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDataProtection();
        services.AddAuditInfrastructure(fixture.Factory.Services.GetRequiredService<IConfiguration>());
        using var secondHost = services.BuildServiceProvider();
        var secondProvider = secondHost.GetRequiredService<IDataProtectionProvider>();

        secondProvider.Should().NotBeSameAs(fixture.Factory.Services.GetRequiredService<IDataProtectionProvider>());
        secondProvider.CreateProtector(purpose).Unprotect(protectedPayload).Should().Be(payload);
    }
}
