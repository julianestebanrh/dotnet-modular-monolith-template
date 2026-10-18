using Microsoft.Extensions.Options;
using MimeKit;
using ModularMonolith.Modules.Notifications.Application;
using ModularMonolith.Modules.Notifications.Infrastructure;

namespace ModularMonolith.UnitTests.Notifications;

public sealed class MimeMessageFactoryTests
{
    private static MimeMessageFactory CreateFactory(Dictionary<string, string>? headers = null) =>
        new(Options.Create(new SmtpSettings
        {
            FromName = "Example App",
            FromEmail = "sender@example.com",
            Headers = headers ?? []
        }));

    [Fact]
    public void Create_WithHtml_ProducesPlainTextThenHtmlAlternative()
    {
        using var message = CreateFactory().Create(new EmailMessage(
            "recipient@example.com", "Confirm email", "Hello\nConfirm here", "<p>Hello</p>"));

        var body = message.Body.Should().BeOfType<MultipartAlternative>().Subject;
        body.Count.Should().Be(2);
        var text = body[0].Should().BeOfType<TextPart>().Subject;
        text.ContentType.MimeType.Should().Be("text/plain");
        text.Text.Should().Be("Hello\nConfirm here");
        var html = body[1].Should().BeOfType<TextPart>().Subject;
        html.ContentType.MimeType.Should().Be("text/html");
        html.Text.Should().Be("<p>Hello</p>");
        message.From.Mailboxes.Should().ContainSingle()
            .Which.Should().Be(new MailboxAddress("Example App", "sender@example.com"));
        message.To.Mailboxes.Should().ContainSingle()
            .Which.Address.Should().Be("recipient@example.com");
        message.Subject.Should().Be("Confirm email");
    }

    [Fact]
    public void Create_WithConfiguredHeader_AppliesSesConfigurationSet()
    {
        using var message = CreateFactory(new() { ["X-SES-CONFIGURATION-SET"] = "transactional" })
            .Create(new EmailMessage("recipient@example.com", "Subject", "Text", "<p>Text</p>"));

        message.Headers["X-SES-CONFIGURATION-SET"].Should().Be("transactional");
        message.Headers.Count(h => h.Field.StartsWith("X-", StringComparison.OrdinalIgnoreCase)).Should().Be(1);
    }

    [Fact]
    public void Create_WithoutConfiguredHeaders_DoesNotAddCustomHeaders()
    {
        using var message = CreateFactory().Create(new EmailMessage("recipient@example.com", "Subject", "Text", "<p>Text</p>"));

        message.Headers.Should().NotContain(h => h.Field.StartsWith("X-", StringComparison.OrdinalIgnoreCase));
    }
}
