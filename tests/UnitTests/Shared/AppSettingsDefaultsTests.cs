using System.Runtime.CompilerServices;
using Microsoft.Extensions.Configuration;
using ModularMonolith.Modules.Identity.Infrastructure.Auth;
using ModularMonolith.Shared.Infrastructure.Outbox;
using ModularMonolith.Shared.Infrastructure.Storage;
#if (IncludePdf)
using ModularMonolith.Modules.Files.Jobs;
using ModularMonolith.Shared.Infrastructure.Pdf;
#endif

namespace ModularMonolith.UnitTests.Shared;

/// <summary>
/// The documented defaults in appsettings.json must stay equal to the defaults compiled into the
/// options classes, so the file never advertises a value the application does not actually use.
/// </summary>
public sealed class AppSettingsDefaultsTests
{
    private static IConfiguration Load([CallerFilePath] string testFile = "")
    {
        var path = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(testFile)!, "../../../src/Api/appsettings.json"));
        return new ConfigurationBuilder().AddJsonFile(path, optional: false).Build();
    }

    [Fact]
    public void Storage_BaseSettings_MatchCodeDefaultsAndDoNotEnableStorage()
    {
        var configuration = Load();
        var options = configuration.GetSection("Storage").Get<FileStorageOptions>()!;
        var defaults = new FileStorageOptions();

        options.MaxFileSizeBytes.Should().Be(defaults.MaxFileSizeBytes);
        options.KeyPrefix.Should().Be(defaults.KeyPrefix);
        // A provider in the base file would switch storage on for every deployment.
        configuration["Storage:Provider"].Should().BeNull();
    }

    [Fact]
    public void Outbox_BaseSettings_MatchCodeDefaults()
    {
        Load().GetSection("Outbox").Get<OutboxOptions>()!.EncryptSensitiveFields
            .Should().Be(new OutboxOptions().EncryptSensitiveFields);
    }

    [Fact]
    public void IdentityTokens_BaseSettings_MatchCodeDefaults()
    {
        var options = Load().GetSection("IdentityTokens").Get<IdentityTokenSettings>()!;
        var defaults = new IdentityTokenSettings();

        options.EmailConfirmationMinutes.Should().Be(defaults.EmailConfirmationMinutes);
        options.PasswordResetMinutes.Should().Be(defaults.PasswordResetMinutes);
    }

    [Fact]
    public void KeyProtection_BaseSettings_DoNotCarrySecrets()
    {
        var configuration = Load();

        configuration["DataProtection:KeyProtection:CertificatePath"].Should().BeEmpty();
        configuration["DataProtection:KeyProtection:CertificatePassword"].Should().BeNull();
        configuration["Storage:S3:SecretKey"].Should().BeNull();
        configuration["Storage:S3:AccessKey"].Should().BeNull();
    }

#if (IncludePdf)
    [Fact]
    public void Pdf_BaseSettings_MatchCodeDefaultsAndDoNotRequireAService()
    {
        var configuration = Load();
        var options = configuration.GetSection("Pdf:Gotenberg").Get<GotenbergOptions>()!;
        var defaults = new GotenbergOptions();

        options.TimeoutSeconds.Should().Be(defaults.TimeoutSeconds);
        options.MaxRequestBytes.Should().Be(defaults.MaxRequestBytes);
        options.MaxPdfBytes.Should().Be(defaults.MaxPdfBytes);
        // A BaseUrl in the base file would make every deployment depend on Gotenberg.
        configuration["Pdf:Gotenberg:BaseUrl"].Should().BeNull();
    }

    [Fact]
    public void FileGeneration_BaseSettings_MatchCodeDefaults()
    {
        Load().GetSection("Files:Generation").Get<FileGenerationOptions>()!.ProcessingLeaseMinutes
            .Should().Be(new FileGenerationOptions().ProcessingLeaseMinutes);
    }
#endif
}
