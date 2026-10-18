using ModularMonolith.Modules.Notifications.Application;
using ModularMonolith.Shared.Application.Ports;

namespace ModularMonolith.Modules.Notifications.Infrastructure;

internal sealed class EmailComposer(ITemplateRenderer renderer) : IEmailComposer
{
    private static readonly Dictionary<string, string> Sources = LoadSources();

    public EmailMessage Compose<TModel>(string templateName, string to, string subject, TModel model)
        where TModel : class =>
        new(to, subject,
            Render(templateName, "txt", TemplateFormat.Text, model),
            Render(templateName, "html", TemplateFormat.Html, model));

    private string Render<TModel>(string name, string extension, TemplateFormat format, TModel model)
        where TModel : class
    {
        if (!Sources.TryGetValue($"templates/{name}.{extension}.liquid", out var source))
        {
            throw new InvalidOperationException($"Unknown email template '{name}'.");
        }

        return renderer.Render($"email/{name}.{extension}", source, format, model);
    }

    private static Dictionary<string, string> LoadSources()
    {
        var assembly = typeof(EmailComposer).Assembly;
        return assembly.GetManifestResourceNames()
            .Where(name => name.StartsWith("templates/", StringComparison.Ordinal))
            .ToDictionary(name => name, name =>
            {
                using var stream = assembly.GetManifestResourceStream(name)!;
                using var reader = new StreamReader(stream);
                return reader.ReadToEnd();
            }, StringComparer.Ordinal);
    }
}
