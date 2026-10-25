using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MimeKit;
using ModularMonolith.Modules.Notifications.Application;
using ModularMonolith.Modules.Notifications.Infrastructure;
using NSubstitute;

namespace ModularMonolith.UnitTests.Notifications;

public sealed class MimeEmailSenderTests
{
    [Fact]
    public async Task SendAsync_PassesOneComposedMessageAndCancellationToTransport()
    {
        var transport = Substitute.For<IMimeMessageTransport>();
        var factory = new MimeMessageFactory(Options.Create(new SmtpSettings { FromEmail = "sender@example.com" }));
        var sender = new MimeEmailSender(factory, transport);
        using var cancellation = new CancellationTokenSource();
        transport.SendAsync(Arg.Do<MimeMessage>(message =>
        {
            message.To.Mailboxes.Should().ContainSingle().Which.Address.Should().Be("recipient@example.com");
            message.Subject.Should().Be("Subject");
            message.TextBody.Should().Be("Text");
            message.HtmlBody.Should().Be("<p>Text</p>");
        }), cancellation.Token).Returns(Task.CompletedTask);

        await sender.SendAsync(new EmailMessage("recipient@example.com", "Subject", "Text", "<p>Text</p>"), cancellation.Token);

        await transport.Received(1).SendAsync(Arg.Any<MimeMessage>(), cancellation.Token);
    }

    [Fact]
    public async Task SendAsync_WithEmptyHost_SkipsSmtpAndLogsWarningWithoutAddressesBodiesOrLinks()
    {
        var logger = Substitute.For<ILogger<SmtpMimeMessageTransport>>();
        logger.IsEnabled(LogLevel.Warning).Returns(true);
        var transport = new SmtpMimeMessageTransport(Options.Create(new SmtpSettings()), logger);
        using var message = new MimeMessage();
        message.To.Add(MailboxAddress.Parse("recipient@example.com"));
        message.Subject = "Subject";
        message.Body = new TextPart("plain") { Text = "https://example.com/auth?token=private-token" };
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await transport.SendAsync(message, cancellation.Token);

        var logs = logger.ReceivedCalls().Where(call => call.GetMethodInfo().Name == "Log").ToList();
        logs.Should().ContainSingle();
        var arguments = logs[0].GetArguments();
        arguments[0].Should().Be(LogLevel.Warning);
        var text = arguments[2]!.ToString();
        text.Should().Be("SmtpSettings.Host is not configured — skipping email send to 1 recipient(s)");
        text.Should().NotContain("private-token").And.NotContain("https://").And.NotContain("recipient@example.com");
    }
}
