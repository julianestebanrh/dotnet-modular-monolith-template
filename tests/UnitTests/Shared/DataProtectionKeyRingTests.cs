using System.Security.Cryptography;
using System.Xml.Linq;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ModularMonolith.Shared.Infrastructure.Auditing;
using ModularMonolith.Shared.Infrastructure.Extensions;
using NSubstitute;

namespace ModularMonolith.UnitTests.Shared;

public sealed class DataProtectionKeyRingTests
{
    private static IConfiguration Configuration(string? certificatePath = null) =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:appdb"] = "Host=localhost;Database=key_ring_tests;Username=postgres;Password=postgres",
            ["DataProtection:KeyProtection:CertificatePath"] = certificatePath
        }).Build();

    [Fact]
    public void AuditInfrastructure_ConfiguresFixedApplicationName()
    {
        var services = new ServiceCollection();
        services.AddDataProtection();
        services.AddAuditInfrastructure(Configuration());
        using var provider = services.BuildServiceProvider();

        provider.GetRequiredService<IOptions<DataProtectionOptions>>().Value.ApplicationDiscriminator
            .Should().Be("ModularMonolith");
        provider.GetRequiredService<IOptions<KeyManagementOptions>>().Value.XmlEncryptor
            .Should().BeNull("Development does not require at-rest protection");
    }

    [Fact]
    public void SharedContext_MapsKeyRingAndPreservesAuditAndInboxTables()
    {
        var options = new DbContextOptionsBuilder<SharedAuditDbContext>()
            .UseNpgsql("Host=localhost;Database=key_ring_tests;Username=postgres;Password=postgres")
            .UseSnakeCaseNamingConvention().Options;
        using var db = new SharedAuditDbContext(options);

        db.Should().BeAssignableTo<IDataProtectionKeyContext>();
        var keyEntity = db.Model.FindEntityType(typeof(DataProtectionKey));
        keyEntity.Should().NotBeNull();
        keyEntity!.GetSchema().Should().Be("shared");
        keyEntity.GetTableName().Should().Be("data_protection_keys");
        db.Model.FindEntityType(typeof(AuditLog))!.GetTableName().Should().Be("audit_logs");
        db.Model.FindEntityType(typeof(ModularMonolith.Shared.Infrastructure.Inbox.InboxMessage))!
            .GetTableName().Should().Be("inbox_messages");
    }

    [Fact]
    public void AuditInfrastructure_WithInvalidCertificatePath_FailsRatherThanIgnoringProtection()
    {
        var services = new ServiceCollection();
        var configuration = Configuration($"missing-certificate-{Guid.NewGuid():N}.pfx");

        var register = () => services.AddAuditInfrastructure(configuration);

        register.Should().Throw<CryptographicException>();
    }

    [Theory]
    [InlineData("Production", null, 1)]
    [InlineData("Production", "", 1)]
    [InlineData("Production", " ", 1)]
    [InlineData("Development", null, 0)]
    [InlineData("Staging", null, 0)]
    public async Task Startup_WithoutCertificate_WarnsOnceOnlyInProduction(
        string environmentName, string? certificatePath, int expectedWarnings)
    {
        var environment = Substitute.For<IHostEnvironment>();
        environment.EnvironmentName.Returns(environmentName);
        var logger = Substitute.For<ILogger>();
        logger.IsEnabled(LogLevel.Warning).Returns(true);
        var loggerFactory = Substitute.For<ILoggerFactory>();
        loggerFactory.CreateLogger(Arg.Any<string>()).Returns(NullLogger.Instance);
        loggerFactory.CreateLogger(typeof(DataProtectionKeyRingExtensions).FullName!).Returns(logger);
        var services = new ServiceCollection();
        services.AddSingleton(environment);
        services.AddSingleton(loggerFactory);
        services.AddAuditInfrastructure(Configuration(certificatePath));
        // Keep the framework's startup key-ring warmup independent of a real database.
        var repository = Substitute.For<IXmlRepository>();
        repository.GetAllElements().Returns(Array.Empty<XElement>());
        services.Configure<KeyManagementOptions>(options => options.XmlRepository = repository);
        using var provider = services.BuildServiceProvider();

        foreach (var service in provider.GetServices<IHostedService>())
            await service.StartAsync(CancellationToken.None);

        var warnings = logger.ReceivedCalls()
            .Where(call => call.GetMethodInfo().Name == nameof(ILogger.Log)
                && call.GetArguments()[0] is LogLevel.Warning)
            .ToList();
        warnings.Should().HaveCount(expectedWarnings);
        if (expectedWarnings > 0)
            warnings[0].GetArguments()[2]!.ToString().Should().Be(
                "Data Protection keys are persisted without encryption at rest. " +
                "Configure DataProtection:KeyProtection:CertificatePath and " +
                "DataProtection:KeyProtection:CertificatePassword in Production.");
    }
}
