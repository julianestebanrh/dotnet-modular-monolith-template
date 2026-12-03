namespace ModularMonolith.Shared.Application.Ports;

/// <summary>
/// Renders explicitly registered models without exposing their values in render errors.
/// </summary>
public interface ITemplateRenderer
{
    /// <summary>
    /// Renders a source with the requested encoding. Render errors never include model values.
    /// </summary>
    /// <param name="templateKey">Identifies the source 1:1 and serves as the parsed template cache key.</param>
    /// <param name="templateSource">The template source associated with the key.</param>
    /// <param name="format">The output encoding to apply to model values.</param>
    /// <param name="model">An explicitly registered template model, exposed as Model.</param>
    /// <typeparam name="TModel">The registered model type.</typeparam>
    /// <returns>The rendered template.</returns>
    string Render<TModel>(string templateKey, string templateSource, TemplateFormat format, TModel model)
        where TModel : class;
}
