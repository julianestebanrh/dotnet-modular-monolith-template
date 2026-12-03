using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using ModularMonolith.IntegrationTests.Infrastructure;
using ModularMonolith.Modules.Notifications.Infrastructure;

namespace ModularMonolith.IntegrationTests.Notifications;

[Collection("Integration")]
public sealed class ProductionSmtpStartupTests(IntegrationTestFixture fixture)
{
    [Theory]
    [InlineData("Host", "", "Host must be a valid SMTP host")]
    [InlineData("FromEmail", "private-invalid-address", "FromEmail must be a single valid email address")]
    [InlineData("Port", "0", "Port must be between 1 and 65535")]
    [InlineData("Username", "private-username", "Username and SmtpSettings:Password must both be non-blank or both be empty")]
    public void Production_InvalidTransport_StopsActualHostEvenWithFakeSender(string key, string value, string error)
    {
        using var factory = fixture.Factory.WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment(Environments.Production);
            builder.ConfigureAppConfiguration((_, configuration) =>
            {
                var values = ProductionSettings();
                values["SmtpSettings:" + key] = value;
                configuration.AddInMemoryCollection(values);
            });
        });

        var start = () => factory.CreateClient();

        var exception = start.Should().Throw<OptionsValidationException>().Which;
        exception.Failures.Should().ContainSingle().Which.Should().Be("SmtpSettings:" + error + " in Production.");
        exception.ToString().Should().NotContain("private-");
    }

    [Fact]
    public void Production_ApprovedUnauthenticatedRelay_StartsActualHost()
    {
        using var factory = fixture.Factory.WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment(Environments.Production);
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(ProductionSettings()));
        });

        using var client = factory.CreateClient();

        factory.Services.GetRequiredService<IHostEnvironment>().IsProduction().Should().BeTrue();
        var settings = factory.Services.GetRequiredService<IOptions<SmtpSettings>>().Value;
        settings.Host.Should().Be("localhost");
        settings.Port.Should().Be(25);
        settings.Username.Should().BeEmpty();
        settings.Password.Should().BeEmpty();
        settings.EnableSsl.Should().BeFalse();
    }

    private static Dictionary<string, string?> ProductionSettings() => new()
    {
        ["AppSettings:BaseUrl"] = "https://owner.example.test",
        ["ForwardedHeaders:KnownProxies:0"] = "127.0.0.1",
        ["SmtpSettings:Host"] = "localhost",
        ["SmtpSettings:Port"] = "25",
        ["SmtpSettings:FromEmail"] = "sender@example.test",
        ["SmtpSettings:Username"] = "",
        ["SmtpSettings:Password"] = "",
        ["SmtpSettings:EnableSsl"] = "false"
    };
}
