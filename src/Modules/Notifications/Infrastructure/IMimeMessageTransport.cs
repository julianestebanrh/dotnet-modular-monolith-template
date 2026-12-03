using MimeKit;

namespace ModularMonolith.Modules.Notifications.Infrastructure;

internal interface IMimeMessageTransport
{
    Task SendAsync(MimeMessage message, CancellationToken ct = default);
}
