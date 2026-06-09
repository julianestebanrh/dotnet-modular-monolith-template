using System.Collections.Concurrent;

namespace ModularMonolith.IntegrationTests.Infrastructure;

/// <summary>
/// In-memory stub that captures all sent emails for assertion.
/// Replaces ModularMonolith.Notifications.Infrastructure.SmtpEmailSender in integration tests.
/// </summary>
public sealed class FakeEmailSender : ModularMonolith.Modules.Notifications.Application.IEmailSender
{
    private readonly ConcurrentBag<SentEmail> _emails = [];

    public IReadOnlyList<SentEmail> SentEmails => [.. _emails];

    public Task SendAsync(string to, string subject, string body, CancellationToken ct = default)
    {
        _emails.Add(new SentEmail(to, subject, body));
        return Task.CompletedTask;
    }

    public void Clear() => _emails.Clear();
}

public sealed record SentEmail(string To, string Subject, string Body);
