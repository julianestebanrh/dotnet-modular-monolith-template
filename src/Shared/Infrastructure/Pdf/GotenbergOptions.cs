namespace ModularMonolith.Shared.Infrastructure.Pdf;

/// <summary>Bound from Pdf:Gotenberg; absent BaseUrl registers no PDF services.</summary>
public sealed class GotenbergOptions
{
    /// <summary>
    /// Required when configured: absolute HTTP(S), without credentials, query or fragment.
    /// Must be an INTERNAL address, never a publicly exposed service. Keep Chromium network access
    /// disabled: all CSS, fonts and images are uploaded, so rendering never needs the network.
    /// </summary>
    public string BaseUrl { get; set; } = "";
    public int TimeoutSeconds { get; set; } = 30;
    public long MaxRequestBytes { get; set; } = 26_214_400;
    public long MaxPdfBytes { get; set; } = 26_214_400;
}
