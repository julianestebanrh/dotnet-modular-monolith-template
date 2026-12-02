using Microsoft.Extensions.Options;

namespace ModularMonolith.Shared.Infrastructure.Templating;

internal sealed class TemplateRendererOptionsValidator : IValidateOptions<TemplateRendererOptions>
{
    public ValidateOptionsResult Validate(string? name, TemplateRendererOptions options) =>
        options.MaxSteps > 0 && options.MaxRecursion > 0
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail("Template execution limits must be positive.");
}
