using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using ModularMonolith.Modules.Files;
using ModularMonolith.Modules.Files.Domain;
using ModularMonolith.Modules.Files.Domain.Enums;

namespace ModularMonolith.UnitTests.Files;

public sealed class GenerationContractTests
{
    [Fact]
    public void RequestedTemplateKey_CanBeStoredBeforeItsVersionIsKnown()
    {
        var result = FileRecord.Request("tests.owner", "document", "opaque", "key", "tests.pdf");
        result.IsError.Should().BeFalse();
        result.Value.TemplateKey.Should().Be("tests.pdf");
        result.Value.TemplateVersion.Should().BeNull();
    }

    [Fact]
    public void SuccessfulTemplateVersion_IsRecordedOnlyWhileProcessing_AndPreservesRequestedIdentity()
    {
        var file = FileRecord.Request("tests.owner", "document", "opaque", "key", "tests.pdf").Value;
        file.RecordTemplateVersion(7).IsError.Should().BeTrue();
        file.TemplateVersion.Should().BeNull();
        file.StartProcessing(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), TimeSpan.FromMinutes(10)).IsError.Should().BeFalse();
        file.RecordTemplateVersion(0).IsError.Should().BeTrue();
        file.TemplateVersion.Should().BeNull();
        file.RecordTemplateVersion(7).IsError.Should().BeFalse();
        file.TemplateVersion.Should().Be("7");
        file.TemplateKey.Should().Be("tests.pdf");
        file.OwnerModule.Should().Be("tests.owner");
        file.OwnerId.Should().Be("opaque");
        file.IdempotencyKey.Should().Be("key");
        file.Status.Should().Be(FileStatus.Processing);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public void Startup_RequiresPdfBaseUrl_EvenWithoutRegisteredOwnerTemplates(string? baseUrl)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Storage:Provider"] = "Local",
            ["Pdf:Gotenberg:BaseUrl"] = baseUrl
        }).Build();
        using var services = new ServiceCollection().AddFilesModule(config).BuildServiceProvider();
        var validate = () => services.GetRequiredService<IStartupValidator>().Validate();
        validate.Should().Throw<OptionsValidationException>()
            .Which.Failures.Should().Contain("Files module requires Pdf:Gotenberg:BaseUrl to be configured.");
    }
}
