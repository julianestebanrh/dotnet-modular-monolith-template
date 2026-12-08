using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MimeKit;
using ModularMonolith.Modules.Notifications.Infrastructure;

namespace ModularMonolith.UnitTests.Notifications;

public sealed class SmtpSendDeadlineTests
{
    [Fact]
    public async Task SendAsync_ToAServerThatNeverAnswers_FailsWithTimeoutAtTheDeadline()
    {
        // Accepts the TCP connection but never sends the SMTP greeting: without an overall deadline the
        // handler would wait for MailKit's per-operation timeout on every step.
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var accepted = listener.AcceptTcpClientAsync();

        var transport = new SmtpMimeMessageTransport(
            Options.Create(new SmtpSettings { Host = "127.0.0.1", Port = port, EnableSsl = false, SendTimeoutSeconds = 1 }),
            NullLogger<SmtpMimeMessageTransport>.Instance);
        var message = new MimeMessage();
        message.From.Add(MailboxAddress.Parse("noreply@example.com"));
        message.To.Add(MailboxAddress.Parse("user@example.com"));

        var stopwatch = Stopwatch.StartNew();
        var act = () => transport.SendAsync(message, CancellationToken.None);

        await act.Should().ThrowAsync<TimeoutException>().WithMessage("*SendTimeoutSeconds (1 s)*");
        stopwatch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(10));
        (await accepted).Dispose();
    }

    [Fact]
    public async Task SendAsync_ManySilentServersAtOnce_AlwaysReportTheOverallDeadline()
    {
        // MailKit's per-operation timeout and the overall deadline share the same duration, so under load either
        // can fire first. Whichever wins, the caller must see the same TimeoutException and message.
        const int deliveries = 32;
        var listeners = Enumerable.Range(0, deliveries).Select(_ =>
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            return listener;
        }).ToList();

        try
        {
            var attempts = listeners.Select(async listener =>
            {
                var transport = new SmtpMimeMessageTransport(
                    Options.Create(new SmtpSettings
                    {
                        Host = "127.0.0.1",
                        Port = ((IPEndPoint)listener.LocalEndpoint).Port,
                        EnableSsl = false,
                        SendTimeoutSeconds = 1,
                    }),
                    NullLogger<SmtpMimeMessageTransport>.Instance);
                var message = new MimeMessage();
                message.From.Add(MailboxAddress.Parse("noreply@example.com"));
                message.To.Add(MailboxAddress.Parse("user@example.com"));
                try
                {
                    await transport.SendAsync(message, CancellationToken.None);
                    return "no exception";
                }
                catch (Exception ex)
                {
                    return $"{ex.GetType().Name}: {ex.Message}";
                }
            }).ToList();

            var outcomes = await Task.WhenAll(attempts);

            outcomes.Should().OnlyContain(o => o.StartsWith("TimeoutException: SMTP delivery exceeded SmtpSettings:SendTimeoutSeconds (1 s)", StringComparison.Ordinal));
        }
        finally
        {
            foreach (var listener in listeners) listener.Stop();
        }
    }

    [Fact]
    public async Task SendAsync_CallerCancellation_IsNotReportedAsATimeout()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var transport = new SmtpMimeMessageTransport(
            Options.Create(new SmtpSettings { Host = "127.0.0.1", Port = port, EnableSsl = false, SendTimeoutSeconds = 30 }),
            NullLogger<SmtpMimeMessageTransport>.Instance);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));

        var act = () => transport.SendAsync(new MimeMessage(), cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(120, true)]
    [InlineData(121, false)]
    public void Validator_BoundsTheSendTimeout(int seconds, bool valid)
    {
        var result = new SmtpSettingsValidator().Validate(null, new SmtpSettings { SendTimeoutSeconds = seconds });

        result.Succeeded.Should().Be(valid);
    }
}
