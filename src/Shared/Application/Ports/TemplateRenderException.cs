namespace ModularMonolith.Shared.Application.Ports;

/// <summary>
/// A rendering failure that exposes only the template key and model type, never the original exception.
/// </summary>
public sealed class TemplateRenderException : Exception
{
    public TemplateRenderException(string templateKey, Type modelType)
        : base($"Failed to render template '{templateKey}' for model '{modelType.Name}'.")
    {
    }
}
