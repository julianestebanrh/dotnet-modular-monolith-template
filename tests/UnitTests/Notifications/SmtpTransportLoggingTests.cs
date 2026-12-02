using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MimeKit;
using ModularMonolith.Modules.Notifications.Infrastructure;

namespace ModularMonolith.UnitTests.Notifications;

public sealed class SmtpTransportLoggingTests
{
    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public async Task SendAsync_WithoutAHost_LogsNeitherRecipientsNorSubject(string host)
    {
        var logger = new CapturingLogger();
        var transport = new SmtpMimeMessageTransport(Options.Create(new SmtpSettings { Host = host }), logger);
        var message = new MimeMessage();
        message.To.Add(MailboxAddress.Parse("private.user@example.com"));
        message.Subject = "Private subject";

        await transport.SendAsync(message, CancellationToken.None);

        logger.Messages.Should().Equal("SmtpSettings.Host is not configured — skipping email send to 1 recipient(s)");
        logger.Levels.Should().Equal(LogLevel.Warning);
        logger.Messages.Should().NotContain(m =>
            m.Contains("private.user@example.com", StringComparison.Ordinal) ||
            m.Contains("Private subject", StringComparison.Ordinal));
    }

    private sealed class CapturingLogger : ILogger<SmtpMimeMessageTransport>
    {
        public List<string> Messages { get; } = [];
        public List<LogLevel> Levels { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Messages.Add(formatter(state, exception));
            Levels.Add(logLevel);
        }
    }
}
