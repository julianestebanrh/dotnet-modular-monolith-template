using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModularMonolith.Modules.Notifications.Application;
using ModularMonolith.Modules.Notifications.EventHandlers;
using ModularMonolith.Shared.Contracts.Events;
using NSubstitute;

namespace ModularMonolith.UnitTests.Notifications;

public sealed class EmailHandlerLoggingTests
{
    private const string Email = "private.user@example.com";
    private const string UserName = "Private Person";
    private const string Token = "secret-token-value";

    [Fact]
    public async Task Handlers_DoNotLogEmailUserNameOrTokens()
    {
        var userId = Guid.NewGuid();
        var sender = Substitute.For<IEmailSender>();
        using var provider = EmailTemplateTestServices.CreateProvider();
        var composer = provider.GetRequiredService<IEmailComposer>();
        var logs = new CapturingLoggerProvider();
        using var factory = LoggerFactory.Create(builder => builder.AddProvider(logs).SetMinimumLevel(LogLevel.Trace));

        await new UserRegisteredEventHandler(sender, composer, factory.CreateLogger<UserRegisteredEventHandler>())
            .HandleAsync(new UserRegisteredEvent(userId, Email, UserName, Token, "https://example.com"), CancellationToken.None);
        await new EmailConfirmationRequestedEventHandler(sender, composer, factory.CreateLogger<EmailConfirmationRequestedEventHandler>())
            .HandleAsync(new EmailConfirmationRequestedEvent(userId, Email, UserName, Token, "https://example.com"), CancellationToken.None);
        await new PasswordResetRequestedEventHandler(sender, composer, factory.CreateLogger<PasswordResetRequestedEventHandler>())
            .HandleAsync(new PasswordResetRequestedEvent(userId, Email, UserName, Token, "https://example.com"), CancellationToken.None);

        logs.Messages.Should().HaveCount(3);
        logs.Messages.Should().OnlyContain(message => message.Contains(userId.ToString(), StringComparison.Ordinal));
        logs.Messages.Should().NotContain(message =>
            message.Contains(Email, StringComparison.Ordinal) ||
            message.Contains(UserName, StringComparison.Ordinal) ||
            message.Contains(Token, StringComparison.Ordinal));
    }

    private sealed class CapturingLoggerProvider : ILoggerProvider
    {
        public List<string> Messages { get; } = [];

        public ILogger CreateLogger(string categoryName) => new CapturingLogger(Messages);

        public void Dispose()
        {
        }

        private sealed class CapturingLogger(List<string> messages) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter) => messages.Add(formatter(state, exception));
        }
    }
}
