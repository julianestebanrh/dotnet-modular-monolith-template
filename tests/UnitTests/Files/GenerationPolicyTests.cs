using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using ModularMonolith.Modules.Files;
using ModularMonolith.Modules.Files.Domain;
using ModularMonolith.Modules.Files.Jobs;
using ModularMonolith.Shared.Application.Ports;

namespace ModularMonolith.UnitTests.Files;

public sealed class GenerationPolicyTests
{
    [Theory]
    [InlineData(PdfRenderFailure.InvalidRequest, true, FileRecord.RenderRejected)]
    [InlineData(PdfRenderFailure.Rejected, true, FileRecord.RenderRejected)]
    [InlineData(PdfRenderFailure.TooLarge, true, FileRecord.GenerationFailed)]
    [InlineData(PdfRenderFailure.Timeout, false, FileRecord.GenerationTimedOut)]
    [InlineData(PdfRenderFailure.ServiceUnavailable, false, FileRecord.PdfServiceUnavailable)]
    [InlineData((PdfRenderFailure)999, false, FileRecord.GenerationFailed)]
    public void PdfFailure_MapsToPermanentFlagAndExactSafeMessage(PdfRenderFailure category, bool permanent, string message)
    {
        var result = GenerationFailure.Classify(new PdfRenderException(category));
        result.IsPermanent.Should().Be(permanent);
        result.SafeMessage.Should().Be(message);
    }

    [Theory]
    [InlineData(FileStorageFailure.ProviderFailure, false)]
    [InlineData(FileStorageFailure.InvalidKey, false)]
    [InlineData(FileStorageFailure.InvalidLifetime, false)]
    [InlineData(FileStorageFailure.SizeLimitExceeded, true)]
    [InlineData((FileStorageFailure)999, false)]
    public void StorageFailure_MapsToPermanentFlagAndExactSafeMessage(FileStorageFailure category, bool permanent)
    {
        var result = GenerationFailure.Classify(new FileStorageException(category, false));
        result.IsPermanent.Should().Be(permanent);
        result.SafeMessage.Should().Be(FileRecord.StorageFailed);
    }

    [Fact]
    public void TemplateFailure_IsPermanent_AndUnexpectedFailureIsTransientWithoutRetainingPayload()
    {
        var template = GenerationFailure.Classify(new TemplateRenderException("private-key", typeof(object)));
        template.IsPermanent.Should().BeTrue();
        template.SafeMessage.Should().Be(FileRecord.TemplateFailed);
        var unexpected = GenerationFailure.Classify(new IOException("private payload"));
        unexpected.IsPermanent.Should().BeFalse();
        unexpected.SafeMessage.Should().Be(FileRecord.GenerationFailed);
        unexpected.ToString().Should().NotContain("private");
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(2, true)]
    [InlineData(3, true)]
    public void RetryCount_TwoIsTheFinalAttempt(int retryCount, bool expected) =>
        GenerationFailure.IsFinalAttempt(retryCount).Should().Be(expected);

    [Theory]
    [InlineData(null, 10)]
    [InlineData("1", 1)]
    [InlineData("240", 240)]
    public void LeaseOptions_DefaultAndBoundariesAreAccepted(string? value, int expected)
    {
        using var provider = Provider(value);
        provider.GetRequiredService<IStartupValidator>().Validate();
        provider.GetRequiredService<IOptions<FileGenerationOptions>>().Value.ProcessingLeaseMinutes.Should().Be(expected);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("241")]
    [InlineData("-1")]
    public void LeaseOptions_OutOfRangeFailsAtStartup(string value)
    {
        using var provider = Provider(value);
        var validate = () => provider.GetRequiredService<IStartupValidator>().Validate();
        validate.Should().Throw<OptionsValidationException>().Which.Failures
            .Should().Contain("Files:Generation:ProcessingLeaseMinutes must be between 1 and 240.");
    }

    private static ServiceProvider Provider(string? value)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Storage:Provider"] = "Local",
            ["Pdf:Gotenberg:BaseUrl"] = "http://localhost:1"
        }.Concat(value is null ? [] : new Dictionary<string, string?>
        {
            ["Files:Generation:ProcessingLeaseMinutes"] = value
        })).Build();
        return new ServiceCollection().AddFilesModule(config).BuildServiceProvider();
    }
}
