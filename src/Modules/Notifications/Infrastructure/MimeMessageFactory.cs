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

        foreach (var (name, value) in _settings.Headers)
            message.Headers.Add(name, value);

        return message;
    }
}
