namespace ModularMonolith.Shared.Application.Ports;

public sealed record PdfRenderRequest(string Html, IReadOnlyList<PdfAsset> Assets, PdfPageOptions? Page = null);

public sealed record PdfAsset(string FileName, byte[] Content);

/// <summary>Paper dimensions and margins in inches; defaults to A4 with half-inch margins.</summary>
public sealed record PdfPageOptions(
    double PaperWidth = 8.27,
    double PaperHeight = 11.7,
    double MarginTop = 0.5,
    double MarginBottom = 0.5,
    double MarginLeft = 0.5,
    double MarginRight = 0.5,
    bool PrintBackground = true,
    bool Landscape = false);
