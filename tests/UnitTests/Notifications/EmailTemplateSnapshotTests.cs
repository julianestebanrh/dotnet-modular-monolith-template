using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using ModularMonolith.Modules.Notifications;
using ModularMonolith.Modules.Notifications.Application;
using ModularMonolith.Shared.Application.Ports;

namespace ModularMonolith.UnitTests.Notifications;

public sealed class EmailTemplateSnapshotTests
{
    private const string ConfirmationLink = "https://app.example.com/auth/confirm-email?email=a%40b.com&token=abc%2Fdef";
    private const string ResetLink = "https://app.example.com/auth/reset-password?email=a%40b.com&token=abc%2Fdef";
    private const string DownloadLink = "https://app.example.com/documents?download=1&owner=example";
    private static readonly string[] Names = ["welcome", "email-confirmation", "password-reset", "document-delivery"];

    public static TheoryData<string, TemplateFormat> Templates => new()
    {
        { "welcome", TemplateFormat.Html }, { "welcome", TemplateFormat.Text },
        { "email-confirmation", TemplateFormat.Html }, { "email-confirmation", TemplateFormat.Text },
        { "password-reset", TemplateFormat.Html }, { "password-reset", TemplateFormat.Text },
        { "document-delivery", TemplateFormat.Html }, { "document-delivery", TemplateFormat.Text }
    };

    [Theory]
    [MemberData(nameof(Templates))]
    public void Render_RealTemplateWithStrictVariables_MatchesSnapshot(string name, TemplateFormat format)
    {
        var rendered = Render(name, format, "Test User");
        rendered.Should().NotBeNullOrWhiteSpace();
        AssertSnapshot(name, format, rendered);
    }

    [Theory]
    [InlineData("welcome")]
    [InlineData("email-confirmation")]
    [InlineData("password-reset")]
    [InlineData("document-delivery")]
    public void Render_EscapesHtmlButPreservesTextAndLink(string name)
    {
        const string userName = "<script>alert(1)</script>";
        var html = Render(name, TemplateFormat.Html, userName);
        var text = Render(name, TemplateFormat.Text, userName);

        html.Should().Contain("&lt;script&gt;alert(1)&lt;/script&gt;").And.NotContain(userName);
        text.Should().Contain(userName);
        var textLink = text.Split('\n').Single(line => line.StartsWith("https://", StringComparison.Ordinal));
        var hrefs = Regex.Matches(html, "href=\"([^\"]+)\"")
            .Select(match => WebUtility.HtmlDecode(match.Groups[1].Value)).ToArray();
        hrefs.Should().Contain(textLink);
        textLink.Should().Be(name switch
        {
            "password-reset" => ResetLink,
            "document-delivery" => DownloadLink,
            _ => ConfirmationLink
        });
    }

    [Theory]
    [InlineData("welcome")]
    [InlineData("email-confirmation")]
    [InlineData("password-reset")]
    [InlineData("document-delivery")]
    public void Render_HtmlWithAccentedName_HasNoNumericEntitiesForTheName(string name)
    {
        var html = Render(name, TemplateFormat.Html, "Julián Muñoz");

        html.Should().Contain("Julián Muñoz").And.NotContain("Juli&#").And.NotContain("Mu&#");
    }

    [Theory]
    [InlineData(TemplateFormat.Html)]
    [InlineData(TemplateFormat.Text)]
    public void Render_DocumentDeliveryAttached_MatchesSnapshot(TemplateFormat format)
    {
        using var provider = EmailTemplateTestServices.CreateProvider();
        var message = provider.GetRequiredService<IEmailComposer>().Compose("document-delivery", "a@b.com", "Subject",
            new DocumentDeliveryModel("Test User", "Here are your requested documents.", ["Report.pdf", "Notes.txt"], DownloadLink, true));

        AssertSnapshot("document-delivery-attached", format,
            format == TemplateFormat.Html ? message.HtmlBody : message.TextBody);
    }

    [Fact]
    public void Render_DocumentDelivery_EncodesMessageAndFileNamesInHtmlOnly()
    {
        using var provider = EmailTemplateTestServices.CreateProvider();
        const string markup = "<script>alert(1)</script>";
        var message = provider.GetRequiredService<IEmailComposer>().Compose("document-delivery", "a@b.com", "Subject",
            new DocumentDeliveryModel("Julián Muñoz", markup, [markup], DownloadLink, true));

        message.HtmlBody.Should().NotContain(markup);
        Regex.Matches(message.HtmlBody, "&lt;script&gt;alert\\(1\\)&lt;/script&gt;").Should().HaveCount(2);
        message.TextBody.Should().Contain(markup);
    }

    [Fact]
    public void EmbeddedResources_ContainExactlyOneHtmlAndTextForEachTemplate()
    {
        var expected = Names.SelectMany(name => new[] { $"templates/{name}.html.liquid", $"templates/{name}.txt.liquid" });
        typeof(NotificationsModule).Assembly.GetManifestResourceNames().Should().BeEquivalentTo(expected);
    }

    [Fact]
    public void SourcesAndCompiledTemplates_HaveOneToOneNamesWithoutOrphans()
    {
        var templates = Path.GetFullPath(Path.Combine(TestDirectory(), "../../../src/Modules/Notifications/Templates"));
        var mjml = Directory.GetFiles(Path.Combine(templates, "Mjml"), "*.mjml")
            .Select(Path.GetFileNameWithoutExtension).ToArray();
        mjml.Should().BeEquivalentTo(Names);
        foreach (var extension in new[] { ".html.liquid", ".txt.liquid" })
        {
            var compiled = Directory.GetFiles(templates, "*" + extension)
                .Select(path => Path.GetFileName(path)[..^extension.Length]);
            compiled.Should().BeEquivalentTo(mjml);
        }
    }

    private static string Render(string name, TemplateFormat format, string userName)
    {
        using var provider = EmailTemplateTestServices.CreateProvider();
        var composer = provider.GetRequiredService<IEmailComposer>();
        var message = name switch
        {
            "welcome" => composer.Compose(name, "a@b.com", "Subject",
                new WelcomeEmailModel("ModularMonolith", userName, ConfirmationLink)),
            "email-confirmation" => composer.Compose(name, "a@b.com", "Subject",
                new EmailConfirmationModel(userName, ConfirmationLink)),
            "password-reset" => composer.Compose(name, "a@b.com", "Subject",
                new PasswordResetModel(userName, ResetLink)),
            "document-delivery" => composer.Compose(name, "a@b.com", "Subject",
                new DocumentDeliveryModel(userName, "Here are your requested documents.", ["Report.pdf", "Notes.txt"], DownloadLink, false)),
            _ => throw new ArgumentOutOfRangeException(nameof(name))
        };
        message.To.Should().Be("a@b.com");
        message.Subject.Should().Be("Subject");
        return format == TemplateFormat.Html ? message.HtmlBody : message.TextBody;
    }

    private static void AssertSnapshot(string name, TemplateFormat format, string actual)
    {
        var extension = format == TemplateFormat.Html ? "html" : "txt";
        var approved = Path.Combine(TestDirectory(), "Snapshots", $"{name}.{extension}.approved");
        if (Environment.GetEnvironmentVariable("UPDATE_SNAPSHOTS") == "1")
            File.WriteAllText(approved, actual, new UTF8Encoding(false));

        var expected = File.Exists(approved) ? File.ReadAllBytes(approved) : [];
        var actualBytes = Encoding.UTF8.GetBytes(actual);
        if (!expected.SequenceEqual(actualBytes))
            File.WriteAllBytes(Path.ChangeExtension(approved, "received"), actualBytes);
        actualBytes.Should().Equal(expected, $"snapshot {approved} must match byte for byte; inspect .received or use UPDATE_SNAPSHOTS=1");
    }

    private static string TestDirectory([CallerFilePath] string sourceFile = "") => Path.GetDirectoryName(sourceFile)!;

}
