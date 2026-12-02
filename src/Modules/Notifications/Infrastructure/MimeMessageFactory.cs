using Microsoft.Extensions.Options;
using MimeKit;
using ModularMonolith.Modules.Notifications.Application;

namespace ModularMonolith.Modules.Notifications.Infrastructure;

internal sealed class MimeMessageFactory(IOptions<SmtpSettings> options)
{
    private readonly SmtpSettings _settings = options.Value;

    public MimeMessage Create(EmailMessage email)
    {
        var message = new MimeMessage();
        message.From.Add(new MailboxAddress(_settings.FromName, _settings.FromEmail));
        message.To.Add(MailboxAddress.Parse(email.To));
        message.Subject = email.Subject;

        message.Body = new MultipartAlternative
        {
            new TextPart("plain") { Text = email.TextBody },
            new TextPart("html") { Text = email.HtmlBody }
        };

        if (email.Attachments is { Count: > 0 })
        {
            var mixed = new Multipart("mixed") { message.Body };
            foreach (var attachment in email.Attachments)
            {
                var contentType = ContentType.TryParse(attachment.ContentType, out var parsed)
                    ? parsed
                    : new ContentType("application", "octet-stream");
                mixed.Add(new MimePart(contentType)
                {
                    Content = new MimeContent(new MemoryStream(attachment.Content, writable: false)),
                    ContentDisposition = new ContentDisposition(ContentDisposition.Attachment),
                    ContentTransferEncoding = ContentEncoding.Base64,
                    FileName = SanitizeFileName(attachment.FileName)
                });
            }
            message.Body = mixed;
        }

        foreach (var (name, value) in _settings.Headers)
            message.Headers.Add(name, value);

        return message;
    }

    private static string SanitizeFileName(string fileName)
    {
        var sanitized = new string(fileName.Where(c => c is not '/' and not '\\' && !char.IsControl(c)).ToArray())
            .TrimStart('.');

        if (sanitized.Length == 0)
            return "attachment";

        return sanitized.Length > 100 ? sanitized[..100] : sanitized;
    }
}
