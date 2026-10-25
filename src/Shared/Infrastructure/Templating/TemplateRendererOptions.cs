namespace ModularMonolith.Shared.Infrastructure.Templating;

public sealed class TemplateRendererOptions
{
    public int MaxSteps { get; set; } = 10_000;
    public int MaxRecursion { get; set; } = 10;
}
