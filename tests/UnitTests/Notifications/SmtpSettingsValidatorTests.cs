using ModularMonolith.Modules.Notifications.Infrastructure;

namespace ModularMonolith.UnitTests.Notifications;

public sealed class SmtpSettingsValidatorTests
{
    [Theory]
    [InlineData("X-SES-CONFIGURATION-SET")]
    [InlineData("x-custom-123")]
    public void Validate_WithAllowedHeaderAndEmptyHost_Succeeds(string key)
    {
        var settings = new SmtpSettings { Headers = new() { [key] = "transactional" } };

        new SmtpSettingsValidator().Validate(null, settings).Succeeded.Should().BeTrue();
    }

    [Theory]
    [InlineData("Bcc")]
    [InlineData("Subject")]
    [InlineData("")]
    [InlineData("X-")]
    [InlineData("X-Bad Name")]
    [InlineData("X-Bad\r\nBcc")]
    [InlineData("X-Bad\n")]
    public void Validate_WithDisallowedHeaderName_FailsWithoutDisclosingValue(string key)
    {
        const string value = "private-header-value";
        var settings = new SmtpSettings { Headers = new() { [key] = value } };

        var result = new SmtpSettingsValidator().Validate(null, settings);

        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().NotContain(value);
        settings.Headers.Should().ContainSingle().Which.Should().Be(new KeyValuePair<string, string>(key, value));
    }

    [Theory]
    [InlineData("")]
    [InlineData("private\r\nBcc: recipient@example.com")]
    [InlineData("private\rvalue")]
    [InlineData("private\nvalue")]
    [InlineData("private\tvalue")]
    [InlineData("private\0value")]
    [InlineData("private\u007fvalue")]
    public void Validate_WithInvalidValue_FailsWithoutDisclosingValue(string value)
    {
        var settings = new SmtpSettings { Headers = new() { ["X-Custom"] = value } };

        var result = new SmtpSettingsValidator().Validate(null, settings);

        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().NotBeNullOrEmpty();
        if (value.Length > 0)
            result.FailureMessage.Should().NotContain(value);
        settings.Headers["X-Custom"].Should().Be(value);
    }

    [Theory]
    [InlineData(998, true)]
    [InlineData(999, false)]
    public void Validate_EnforcesHeaderValueLengthBoundary(int length, bool valid)
    {
        var value = new string('a', length);
        var settings = new SmtpSettings { Headers = new() { ["X-Custom"] = value } };

        var result = new SmtpSettingsValidator().Validate(null, settings);

        result.Succeeded.Should().Be(valid);
        if (!valid)
            result.FailureMessage.Should().NotContain(value);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(-1, false)]
    [InlineData(1, true)]
    [InlineData(5_242_880, true)]
    public void Validate_RequiresPositiveAttachmentLimit(long limit, bool valid)
    {
        var settings = new SmtpSettings { AttachmentMaxBytes = limit };

        var result = new SmtpSettingsValidator().Validate(null, settings);

        result.Succeeded.Should().Be(valid);
        settings.AttachmentMaxBytes.Should().Be(limit);
        if (!valid)
            result.FailureMessage.Should().Be("SmtpSettings:AttachmentMaxBytes must be greater than zero.");
    }

    [Fact]
    public void Settings_DefaultAttachmentLimit_IsFiveMegabytes()
    {
        new SmtpSettings().AttachmentMaxBytes.Should().Be(5_242_880);
    }

    [Fact]
    public void Validate_WithDefaultSettings_Succeeds()
    {
        new SmtpSettingsValidator().Validate(null, new SmtpSettings()).Succeeded.Should().BeTrue();
    }
}
