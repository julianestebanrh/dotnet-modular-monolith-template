using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using ModularMonolith.Modules.Notifications;
using ModularMonolith.Modules.Notifications.Application;
using ModularMonolith.Modules.Notifications.Infrastructure;

namespace ModularMonolith.UnitTests.Notifications;

public sealed class SmtpOptionsRegistrationTests
{
    private static ServiceProvider CreateProvider(string header)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [$"SmtpSettings:Headers:{header}"] = "private-header-value"
        }).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddNotificationsModule(configuration);
        return services.BuildServiceProvider();
    }

    [Fact]
    public void Options_WithInvalidHeader_ThrowWhenResolved()
    {
        using var provider = CreateProvider("Bcc");

        var resolve = () => provider.GetRequiredService<IOptions<SmtpSettings>>().Value;

        resolve.Should().Throw<OptionsValidationException>()
            .Which.Message.Should().NotContain("private-header-value");
    }

    [Fact]
    public void StartupValidation_WithInvalidHeader_FailsBeforeSenderResolution()
    {
        using var provider = CreateProvider("Subject");

        var start = () => provider.GetRequiredService<IStartupValidator>().Validate();

        start.Should().Throw<OptionsValidationException>()
            .Which.Message.Should().NotContain("private-header-value");
    }

    [Fact]
    public void Module_WithValidHeadersAndEmptyHost_BindsOptionsAndResolvesSender()
    {
        using var provider = CreateProvider("X-SES-CONFIGURATION-SET");
        using var scope = provider.CreateScope();

        provider.GetRequiredService<IStartupValidator>().Validate();

        var settings = provider.GetRequiredService<IOptions<SmtpSettings>>().Value;
        settings.Host.Should().BeEmpty();
        settings.Headers.Should().ContainSingle().Which.Key.Should().Be("X-SES-CONFIGURATION-SET");
        settings.Headers["X-SES-CONFIGURATION-SET"].Should().Be("private-header-value");
        scope.ServiceProvider.GetRequiredService<IEmailSender>().Should().BeOfType<MimeEmailSender>();
        scope.ServiceProvider.GetRequiredService<IMimeMessageTransport>().Should().BeOfType<SmtpMimeMessageTransport>();
        scope.ServiceProvider.GetRequiredService<MimeMessageFactory>().Should().NotBeNull();
    }
}
