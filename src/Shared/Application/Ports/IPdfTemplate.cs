namespace ModularMonolith.Shared.Application.Ports;

/// <summary>
/// PDF template defined and registered in DI by its owner module. Files executes it by key
/// without depending on business model types. Register ModelType with AddTemplateModel&lt;T&gt;().
/// Never log model values or rendered HTML.
/// </summary>
public interface IPdfTemplate
{
    string OwnerModule { get; }
    string Key { get; }
    int Version { get; }

    /// <summary>
    /// Liquid source rendered through ITemplateRenderer in Html format with the model variable Model.
    /// </summary>
    string HtmlSource { get; }

    /// <summary>Local multipart assets only, never remote URLs.</summary>
    IReadOnlyList<PdfAsset> Assets { get; }
    PdfPageOptions? Page { get; }
    Type ModelType { get; }
}
