using ErrorOr;

namespace ModularMonolith.Shared.Application.Ports;

/// <summary>
/// Owner-implemented, read-only model lookup for a template key. The owner decides snapshot
/// versus live data and MUST authorize and scope the lookup inside its provider. Providers
/// must be idempotent and must not log model values. Register the model type with
/// AddTemplateModel&lt;T&gt;() before rendering it.
/// </summary>
public interface IPdfModelProvider
{
    string TemplateKey { get; }
    Task<ErrorOr<object>> GetModelAsync(PdfModelRequest request, CancellationToken ct);
}

/// <summary>
/// Typed owner provider bridged to the non-generic port for Files dispatch without reflection.
/// The owner decides snapshot versus live data, MUST authorize/scope every lookup, must be
/// idempotent and must not log model values. Register TModel with AddTemplateModel&lt;TModel&gt;().
/// </summary>
public interface IPdfModelProvider<TModel> : IPdfModelProvider where TModel : class
{
    new Task<ErrorOr<TModel>> GetModelAsync(PdfModelRequest request, CancellationToken ct);

    async Task<ErrorOr<object>> IPdfModelProvider.GetModelAsync(PdfModelRequest request, CancellationToken ct)
    {
        var result = await GetModelAsync(request, ct);
        if (result.IsError) return result.Errors;
        return (object)result.Value;
    }
}
