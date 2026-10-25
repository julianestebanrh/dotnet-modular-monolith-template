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
    public void EmailMessage_WithoutAttachments_PreservesFourArgumentEquality()
    {
        var email = new EmailMessage("recipient@example.com", "Subject", "Text", "<p>Text</p>");

        email.Attachments.Should().BeNull();
        email.Should().Be(new EmailMessage("recipient@example.com", "Subject", "Text", "<p>Text</p>", null));
    }

    [Fact]
    public void Create_WithEmptyAttachments_PreservesAlternativeBody()
    {
        using var message = CreateFactory().Create(new EmailMessage(
            "recipient@example.com", "Subject", "Text", "<p>Text</p>", []));

        var body = message.Body.Should().BeOfType<MultipartAlternative>().Subject;
        body.Count.Should().Be(2);
        body[0].Should().BeOfType<TextPart>().Which.Text.Should().Be("Text");
        body[1].Should().BeOfType<TextPart>().Which.Text.Should().Be("<p>Text</p>");
        message.Attachments.Should().BeEmpty();
    }

    [Fact]
    public void Create_WithAttachments_ProducesMixedWithAlternativeThenExactAttachments()
    {
        EmailAttachment[] attachments =
        [
            new("report.pdf", "application/pdf", [0, 1, 2, 127, 128, 255]),
            new("notes.txt", "text/plain", "Notes with accents: café"u8.ToArray())
        ];
        using var original = CreateFactory(new() { ["X-SES-CONFIGURATION-SET"] = "transactional" })
            .Create(new EmailMessage("recipient@example.com", "Documents", "Text", "<p>Text</p>", attachments));
        using var stream = new MemoryStream();
        original.WriteTo(stream);
        stream.Position = 0;
        using var message = MimeMessage.Load(stream);

        var body = message.Body.Should().BeOfType<Multipart>().Subject;
        body.ContentType.MimeType.Should().Be("multipart/mixed");
        body.Count.Should().Be(3);
        var alternative = body[0].Should().BeOfType<MultipartAlternative>().Subject;
        alternative.Count.Should().Be(2);
        var text = alternative[0].Should().BeOfType<TextPart>().Subject;
        text.ContentType.MimeType.Should().Be("text/plain");
        text.Text.Should().Be("Text");
        var html = alternative[1].Should().BeOfType<TextPart>().Subject;
        html.ContentType.MimeType.Should().Be("text/html");
        html.Text.Should().Be("<p>Text</p>");
        message.Attachments.Should().HaveCount(attachments.Length);
        for (var i = 0; i < attachments.Length; i++)
        {
            var part = body[i + 1].Should().BeAssignableTo<MimePart>().Subject;
            part.ContentDisposition!.Disposition.Should().Be(ContentDisposition.Attachment);
            part.FileName.Should().Be(attachments[i].FileName);
            part.ContentType.MimeType.Should().Be(attachments[i].ContentType);
            using var content = new MemoryStream();
            part.Content!.DecodeTo(content);
            content.ToArray().Should().Equal(attachments[i].Content);
        }
        message.From.Mailboxes.Should().ContainSingle()
            .Which.Should().Be(new MailboxAddress("Example App", "sender@example.com"));
        message.To.Mailboxes.Should().ContainSingle().Which.Address.Should().Be("recipient@example.com");
        message.Subject.Should().Be("Documents");
        message.Headers["X-SES-CONFIGURATION-SET"].Should().Be("transactional");
    }

    [Theory]
    [InlineData("../folder\\report\r\n\t\0.pdf", "folderreport.pdf")]
    [InlineData(".hidden.pdf", "hidden.pdf")]
    [InlineData("...report.pdf", "report.pdf")]
    [InlineData("résumé.pdf", "résumé.pdf")]
    [InlineData("report\u007f\u0085.pdf", "report.pdf")]
    [InlineData("...", "attachment")]
    [InlineData("/\\\r\n\0", "attachment")]
    [InlineData("", "attachment")]
    public void Create_WithUnsafeAttachmentFileName_SanitizesFileName(string fileName, string expected)
    {
        using var message = CreateFactory().Create(new EmailMessage(
            "recipient@example.com", "Subject", "Text", "<p>Text</p>",
            [new EmailAttachment(fileName, "application/pdf", [1, 2, 3])]));

        var part = message.Attachments.Should().ContainSingle().Subject.Should().BeAssignableTo<MimePart>().Subject;
        part.FileName.Should().Be(expected);
        part.ContentDisposition!.FileName.Should().Be(expected);
        part.FileName.Should().NotContain("/").And.NotContain("\\");
        part.FileName.Should().NotStartWith(".");
        part.FileName.Any(char.IsControl).Should().BeFalse();
    }

    [Theory]
    [InlineData(99)]
    [InlineData(100)]
    [InlineData(101)]
    [InlineData(150)]
    public void Create_WithAttachmentFileName_BoundsLengthTo100Characters(int length)
    {
        using var message = CreateFactory().Create(new EmailMessage(
            "recipient@example.com", "Subject", "Text", "<p>Text</p>",
            [new EmailAttachment(new string('a', length), "application/pdf", [])]));

        var part = message.Attachments.Should().ContainSingle().Subject.Should().BeAssignableTo<MimePart>().Subject;
        part.FileName.Should().Be(new string('a', Math.Min(length, 100)));
    }

    [Theory]
    [InlineData("not a content type")]
    [InlineData("")]
    [InlineData("application/")]
    public void Create_WithInvalidAttachmentContentType_FallsBackToOctetStream(string contentType)
    {
        using var message = CreateFactory().Create(new EmailMessage(
            "recipient@example.com", "Subject", "Text", "<p>Text</p>",
            [new EmailAttachment("report.bin", contentType, [0, 128, 255])]));

        var part = message.Attachments.Should().ContainSingle().Subject.Should().BeAssignableTo<MimePart>().Subject;
        part.ContentType.MimeType.Should().Be("application/octet-stream");
        part.ContentDisposition!.Disposition.Should().Be(ContentDisposition.Attachment);
        using var content = new MemoryStream();
        part.Content!.DecodeTo(content);
        content.ToArray().Should().Equal(new byte[] { 0, 128, 255 });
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
