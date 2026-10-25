using Microsoft.Extensions.DependencyInjection;
using ModularMonolith.Modules.Notifications.Application;

namespace ModularMonolith.UnitTests.Notifications;

public sealed class EmailComposerTests
{
    [Fact]
    public void Compose_WithUnknownTemplate_IdentifiesTemplateWithoutExposingModelValues()
    {
        using var provider = EmailTemplateTestServices.CreateProvider();
        var composer = provider.GetRequiredService<IEmailComposer>();
        var model = new WelcomeEmailModel("private-app", "private-name", "https://example.com/private-token");

        var act = () => composer.Compose("unknown-template", "private@example.com", "private-subject", model);

        var exception = act.Should().Throw<InvalidOperationException>().Which;
        exception.Message.Should().Be("Unknown email template 'unknown-template'.");
        exception.ToString().Should().NotContain("private-").And.NotContain("private@example.com");
        exception.InnerException.Should().BeNull();
        var message = composer.Compose("welcome", "recipient@example.com", "Subject", model);
        message.To.Should().Be("recipient@example.com");
        message.Subject.Should().Be("Subject");
        message.TextBody.Should().Contain(model.UserName);
        message.HtmlBody.Should().Contain(model.UserName);
    }
}
