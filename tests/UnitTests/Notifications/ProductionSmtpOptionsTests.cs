using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using MimeKit;
using ModularMonolith.Modules.Notifications;
using ModularMonolith.Modules.Notifications.Application;
using ModularMonolith.Modules.Notifications.Infrastructure;
using NSubstitute;

namespace ModularMonolith.UnitTests.Notifications;

public sealed class ProductionSmtpOptionsTests
{
    private const string HostError = "SmtpSettings:Host must be a valid SMTP host in Production.";
    private const string FromError = "SmtpSettings:FromEmail must be a single valid email address in Production.";
    private const string PortError = "SmtpSettings:Port must be between 1 and 65535 in Production.";
    private const string CredentialsError = "SmtpSettings:Username and SmtpSettings:Password must both be non-blank or both be empty in Production.";

    [Theory]
    [InlineData("Host", "", HostError)]
    [InlineData("Host", "  ", HostError)]
    [InlineData("Host", "smtp://private-host.example.com", HostError)]
    [InlineData("Host", "private-host.example.com:587", HostError)]
    [InlineData("Host", "private-host\r\n.example.com", HostError)]
    [InlineData("FromEmail", "", FromError)]
    [InlineData("FromEmail", " ", FromError)]
    [InlineData("FromEmail", "private-invalid-address", FromError)]
    [InlineData("FromEmail", "private@", FromError)]
    [InlineData("FromEmail", "Private Sender <private@example.com>", FromError)]
    [InlineData("FromEmail", "private@example.com, other@example.com", FromError)]
    [InlineData("FromEmail", "private@example.com\r\nBcc: other@example.com", FromError)]
    [InlineData("Port", "0", PortError)]
    [InlineData("Port", "-1", PortError)]
    [InlineData("Port", "65536", PortError)]
    [InlineData("Username", "private-username", CredentialsError)]
    [InlineData("Username", " ", CredentialsError)]
    [InlineData("Password", "private-password", CredentialsError)]
    [InlineData("Password", " ", CredentialsError)]
    public void Startup_WithInvalidProductionTransport_FailsWithoutEchoingConfiguration(
        string key, string value, string expectedError)
    {
        using var provider = CreateProvider(Environments.Production, new() { [key] = value });

        var start = () => provider.GetRequiredService<IStartupValidator>().Validate();

        var exception = start.Should().Throw<OptionsValidationException>().Which;
        exception.Failures.Should().Equal(expectedError);
        exception.ToString().Should().NotContain("private-");
        provider.GetRequiredService<IConfiguration>()["SmtpSettings:" + key].Should().Be(value);
    }

    [Fact]
    public void OptionsMonitor_AfterConfigurationReload_PreservesBindingAndChangeNotifications()
    {
        using var provider = CreateProvider(Environments.Production);
        var configuration = (IConfigurationRoot)provider.GetRequiredService<IConfiguration>();
        var monitor = provider.GetRequiredService<IOptionsMonitor<SmtpSettings>>();
        var observedPorts = new List<int>();
        using var subscription = monitor.OnChange(settings => observedPorts.Add(settings.Port));
        monitor.CurrentValue.Port.Should().Be(587);

        configuration["SmtpSettings:Port"] = "25";
        configuration.Reload();

        monitor.CurrentValue.Port.Should().Be(25);
        observedPorts.Should().Equal(25);
    }

    [Theory]
    [InlineData("Port")]
    [InlineData("EnableSsl")]
    [InlineData("AttachmentMaxBytes")]
    public void Startup_WithUnconvertibleSetting_DoesNotExposeBinderInnerExceptions(string key)
    {
        using var provider = CreateProvider(Environments.Production, new() { [key] = "private-secret-value" });

        var start = () => provider.GetRequiredService<IStartupValidator>().Validate();

        var exception = start.Should().Throw<OptionsValidationException>().Which;
        exception.Failures.Should().Equal("SmtpSettings contains an invalid configuration value; check setting types.");
        exception.ToString().Should().NotContain("private-secret-value");
        exception.InnerException.Should().BeNull();
    }

    [Theory]
    [InlineData("localhost", 1, false, "", "")]
    [InlineData("relay.example.com", 25, false, "", "")]
    [InlineData("127.0.0.1", 65535, true, "", "")]
    [InlineData("::1", 587, true, "private-username", "private-password")]
    public void Startup_WithValidProductionTransport_AllowsRelayAndPairedCredentials(
        string host, int port, bool enableSsl, string username, string password)
    {
        using var provider = CreateProvider(Environments.Production, new()
        {
            ["Host"] = host, ["Port"] = port.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["EnableSsl"] = enableSsl.ToString(), ["Username"] = username, ["Password"] = password,
            ["Headers:X-SES-CONFIGURATION-SET"] = "transactional"
        });

        provider.GetRequiredService<IStartupValidator>().Validate();

        var settings = provider.GetRequiredService<IOptions<SmtpSettings>>().Value;
        settings.Host.Should().Be(host);
        settings.Port.Should().Be(port);
        settings.EnableSsl.Should().Be(enableSsl);
        settings.Username.Should().Be(username);
        settings.Password.Should().Be(password);
        settings.Headers.Should().ContainKey("X-SES-CONFIGURATION-SET");
        using var scope = provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<IEmailSender>().Should().BeOfType<MimeEmailSender>();
    }

    [Theory]
    [InlineData("Development", "", 587, true)]
    [InlineData("Development", "localhost", 1025, false)]
    [InlineData("Docker", "localhost", 1025, false)]
    public void Startup_OutsideProduction_PreservesAbsentHostAndMailpit(
        string environment, string host, int port, bool enableSsl)
    {
        using var provider = CreateProvider(environment, new()
        {
            ["Host"] = host, ["Port"] = port.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["EnableSsl"] = enableSsl.ToString()
        });

        provider.GetRequiredService<IStartupValidator>().Validate();

        var settings = provider.GetRequiredService<IOptions<SmtpSettings>>().Value;
        settings.Host.Should().Be(host);
        settings.Port.Should().Be(port);
        settings.EnableSsl.Should().Be(enableSsl);
    }

    [Theory]
    [InlineData("AttachmentMaxBytes", "0", "SmtpSettings:AttachmentMaxBytes must be greater than zero.")]
    [InlineData("Headers:Bcc", "private-header-value", "SmtpSettings:Headers names must use X- followed by letters, digits or hyphens.")]
    [InlineData("Headers:X-Custom", "private\r\nheader", "SmtpSettings:Headers values must be non-empty, at most 998 characters and contain no control characters.")]
    public void Startup_InProduction_PreservesAttachmentAndHeaderValidation(string key, string value, string error)
    {
        using var provider = CreateProvider(Environments.Production, new() { [key] = value });

        var start = () => provider.GetRequiredService<IStartupValidator>().Validate();

        start.Should().Throw<OptionsValidationException>().Which.Failures.Should().Equal(error);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public async Task Send_InProduction_WithBypassedOptionsValidation_StillRejectsMissingHost(string host)
    {
        using var provider = CreateProvider(Environments.Production);
        // Options.Create bypasses startup validation; the transport must not acknowledge a no-send.
        var transport = ActivatorUtilities.CreateInstance<SmtpMimeMessageTransport>(provider,
            Options.Create(new SmtpSettings { Host = host }));
        using var message = new MimeMessage();

        var send = () => transport.SendAsync(message);

        (await send.Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().Be(HostError);
    }

    private static ServiceProvider CreateProvider(string environment, Dictionary<string, string?>? overrides = null)
    {
        var values = new Dictionary<string, string?>
        {
            ["SmtpSettings:Host"] = "smtp.example.com", ["SmtpSettings:FromEmail"] = "sender@example.com"
        };
        foreach (var (key, value) in overrides ?? [])
            values["SmtpSettings:" + key] = value;
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var hostEnvironment = Substitute.For<IHostEnvironment>();
        hostEnvironment.EnvironmentName.Returns(environment);
        var services = new ServiceCollection();
        services.AddSingleton(hostEnvironment);
        services.AddSingleton<IConfiguration>(configuration);
        services.AddLogging();
        services.AddNotificationsModule(configuration);
        return services.BuildServiceProvider();
    }
}
