namespace ModularMonolith.Shared.Application.Ports;

/// <summary>
/// Converts HTML and uploaded assets to PDF. Assets are referenced by their relative file names,
/// never fetched URLs. Chromium network access and JavaScript must remain disabled on the service.
/// </summary>
public interface IPdfRenderer
{
    /// <summary>
    /// Returns a caller-owned, seekable stream positioned at zero. HTML plus assets and the returned
    /// PDF each default to a 25 MB limit. At most 100 assets; each name is at most 255 UTF-8 bytes,
    /// unique (case-insensitive), not index.html, and has no separators, '..', colon or controls.
    /// Caller cancellation propagates unchanged; other failures use a safe category-only exception.
    /// </summary>
    Task<Stream> RenderAsync(PdfRenderRequest request, CancellationToken ct = default);
}
