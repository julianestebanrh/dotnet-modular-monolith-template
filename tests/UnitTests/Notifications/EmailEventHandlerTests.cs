using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MimeKit;
using ModularMonolith.Modules.Notifications.Infrastructure;
using ModularMonolith.Modules.Notifications.Application;
using ModularMonolith.Modules.Notifications.EventHandlers;
using ModularMonolith.Shared.Contracts.Events;
using NSubstitute;

namespace ModularMonolith.UnitTests.Notifications;

public sealed class EmailEventHandlerTests
{
    private static void AssertHtml(IEmailSender sender)
    {
        var message = (EmailMessage)sender.ReceivedCalls().Single().GetArguments()[0]!;
        message.HtmlBody.Should().NotBeNullOrWhiteSpace();
        var link = message.TextBody.Split('\n').Single(line => line.StartsWith("https://", StringComparison.Ordinal));
        Regex.Matches(message.HtmlBody, "href=\"([^\"]+)\"")
            .Select(match => WebUtility.HtmlDecode(match.Groups[1].Value)).Should().Contain(link);
        using var mime = new MimeMessageFactory(Options.Create(new SmtpSettings { FromEmail = "sender@example.com" }))
            .Create(message);
        var body = mime.Body.Should().BeOfType<MultipartAlternative>().Subject;
        body.Select(part => part.ContentType.MimeType).Should().Equal("text/plain", "text/html");
        mime.TextBody.Should().Be(message.TextBody);
        mime.HtmlBody.Should().Be(message.HtmlBody);
    }

    private const string Email = "user+test@example.com";
    private const string UserName = "Test User";
    private const string Token = "token+/=";
    private const string BaseUrl = "https://example.com";
    private const string ConfirmationLink = "https://example.com/auth/confirm-email?email=user%2Btest%40example.com&token=token%2B%2F%3D";

    [Fact]
    public async Task UserRegistered_PreservesSubjectTextAndTokenEscaping()
    {
        var sender = Substitute.For<IEmailSender>();
        using var provider = EmailTemplateTestServices.CreateProvider();
        var handler = new UserRegisteredEventHandler(sender, provider.GetRequiredService<IEmailComposer>(),
            NullLogger<UserRegisteredEventHandler>.Instance);
        using var cancellation = new CancellationTokenSource();

        await handler.HandleAsync(new UserRegisteredEvent(Guid.NewGuid(), Email, UserName, Token, BaseUrl), cancellation.Token);

        await sender.Received(1).SendAsync(Arg.Is<EmailMessage>(message => message == new EmailMessage(Email, "Welcome! Please confirm your email",
            "Welcome to ModularMonolith, Test User!\n\n" +
            "Please confirm your email address by clicking the link below:\n" +
            ConfirmationLink + "\n\n" +
            "If you did not create this account, you can safely ignore this email.", message.HtmlBody)), cancellation.Token);
        AssertHtml(sender);
    }

    [Fact]
    public async Task EmailConfirmationRequested_PreservesSubjectTextAndTokenEscaping()
    {
        var sender = Substitute.For<IEmailSender>();
        using var provider = EmailTemplateTestServices.CreateProvider();
        var handler = new EmailConfirmationRequestedEventHandler(sender, provider.GetRequiredService<IEmailComposer>(),
            NullLogger<EmailConfirmationRequestedEventHandler>.Instance);
        using var cancellation = new CancellationTokenSource();

        await handler.HandleAsync(new EmailConfirmationRequestedEvent(Guid.NewGuid(), Email, UserName, Token, BaseUrl), cancellation.Token);

        await sender.Received(1).SendAsync(Arg.Is<EmailMessage>(message => message == new EmailMessage(Email, "Confirm your email address",
            "Hello Test User,\n\n" +
            "Please confirm your email address by clicking the link below:\n" +
            ConfirmationLink + "\n\n" +
            "If you did not request this, you can safely ignore this email.", message.HtmlBody)), cancellation.Token);
        AssertHtml(sender);
    }

    [Fact]
    public async Task PasswordResetRequested_PreservesSubjectTextAndTokenEscaping()
    {
        var sender = Substitute.For<IEmailSender>();
        using var provider = EmailTemplateTestServices.CreateProvider();
        var handler = new PasswordResetRequestedEventHandler(sender, provider.GetRequiredService<IEmailComposer>(),
            NullLogger<PasswordResetRequestedEventHandler>.Instance);
        using var cancellation = new CancellationTokenSource();

        await handler.HandleAsync(new PasswordResetRequestedEvent(Guid.NewGuid(), Email, UserName, Token, BaseUrl), cancellation.Token);

        await sender.Received(1).SendAsync(Arg.Is<EmailMessage>(message => message == new EmailMessage(Email, "Password reset request",
            "Hello Test User,\n\n" +
            "We received a request to reset the password for your account.\n" +
            "Click the link below to set a new password:\n" +
            "https://example.com/auth/reset-password?email=user%2Btest%40example.com&token=token%2B%2F%3D\n\n" +
            "This link will expire shortly. If you did not request a password reset,\n" +
            "you can safely ignore this email — your password will not be changed.", message.HtmlBody)), cancellation.Token);
        AssertHtml(sender);
    }
}
