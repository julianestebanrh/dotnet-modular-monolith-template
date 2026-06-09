namespace ModularMonolith.Modules.Notifications.Application;

/// <summary>
/// Module-owned email sending port. Only the Notifications module implements and consumes this interface.
/// Identity and other modules MUST NOT reference this — they publish events to the Outbox instead.
/// </summary>
public interface IEmailSender
{
    Task SendAsync(string to, string subject, string body, CancellationToken ct = default);
}
