using ModularMonolith.Modules.Notifications.Application;

namespace ModularMonolith.Modules.Notifications.Infrastructure;

internal sealed class MimeEmailSender(
    MimeMessageFactory factory,
    IMimeMessageTransport transport) : IEmailSender
{
    public async Task SendAsync(EmailMessage message, CancellationToken ct = default)
    {
        using var mimeMessage = factory.Create(message);
        await transport.SendAsync(mimeMessage, ct);
    }
}
