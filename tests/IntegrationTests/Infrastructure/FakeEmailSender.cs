using System.Collections.Concurrent;
using ModularMonolith.Modules.Notifications.Application;

namespace ModularMonolith.IntegrationTests.Infrastructure;

/// <summary>
/// In-memory stub that captures all sent emails for assertion.
/// Replaces the Notifications module's MIME email sender in integration tests.
/// </summary>
public sealed class FakeEmailSender : IEmailSender
{
    private readonly ConcurrentBag<EmailMessage> _emails = [];

    public IReadOnlyList<EmailMessage> Messages => [.. _emails];

    public IReadOnlyList<SentEmail> SentEmails => _emails
        .Select(message => new SentEmail(message.To, message.Subject, message.TextBody, message.HtmlBody))
        .ToArray();

    public Task SendAsync(EmailMessage message, CancellationToken ct = default)
    {
        _emails.Add(message);
        return Task.CompletedTask;
    }

    public void Clear() => _emails.Clear();
}

public sealed record SentEmail(string To, string Subject, string TextBody, string HtmlBody);
