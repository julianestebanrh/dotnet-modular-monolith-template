using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ModularMonolith.Shared.Application.Ports;

namespace ModularMonolith.Shared.Infrastructure.Pdf;

internal sealed class GotenbergPdfRenderer(
    HttpClient client,
    IOptions<GotenbergOptions> options,
    ILogger<GotenbergPdfRenderer> logger) : IPdfRenderer
{
    private static readonly Action<ILogger, int, long, Exception?> LogStatus = LoggerMessage.Define<int, long>(
        LogLevel.Information, new EventId(1, "PdfStatus"), "PDF service returned status {StatusCode} for {RequestBytes} request bytes");
    private static readonly Action<ILogger, long, Exception?> LogSize = LoggerMessage.Define<long>(
        LogLevel.Information, new EventId(2, "PdfSize"), "PDF service returned {PdfBytes} PDF bytes");

    public async Task<Stream> RenderAsync(PdfRenderRequest request, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var size = Validate(request);
        // The single render deadline covers headers and the bounded streaming read, so a stalled
        // body cannot hold a render open indefinitely (HttpClient.Timeout is disabled by registration).
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(options.Value.TimeoutSeconds));
        try
        {
            using var multipart = CreateMultipart(request);
            using var message = new HttpRequestMessage(HttpMethod.Post, "forms/chromium/convert/html") { Content = multipart };
            message.Headers.Add("Gotenberg-Trace", Guid.NewGuid().ToString("D"));
            using var response = await client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            LogStatus(logger, (int)response.StatusCode, size, null);
            if (!response.IsSuccessStatusCode)
                throw new PdfRenderException((int)response.StatusCode >= 500 ? PdfRenderFailure.ServiceUnavailable : PdfRenderFailure.Rejected);
            if (response.Content.Headers.ContentLength > options.Value.MaxPdfBytes)
                throw new PdfRenderException(PdfRenderFailure.TooLarge);
            if (!string.Equals(response.Content.Headers.ContentType?.MediaType, "application/pdf", StringComparison.OrdinalIgnoreCase))
                throw new PdfRenderException(PdfRenderFailure.Rejected);

            await using var source = await response.Content.ReadAsStreamAsync(deadline.Token);
            var result = new MemoryStream();
            try
            {
                var buffer = new byte[81920];
                int count;
                while ((count = await source.ReadAsync(buffer, deadline.Token)) != 0)
                {
                    if (count > options.Value.MaxPdfBytes - result.Length)
                        throw new PdfRenderException(PdfRenderFailure.TooLarge);
                    await result.WriteAsync(buffer.AsMemory(0, count), deadline.Token);
                }
                if (result.Length < 5 || !result.GetBuffer().AsSpan(0, 5).SequenceEqual("%PDF-"u8))
                    throw new PdfRenderException(PdfRenderFailure.Rejected);
                LogSize(logger, result.Length, null);
                result.Position = 0;
                return result;
            }
            catch
            {
                await result.DisposeAsync();
                throw;
            }
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested && !ct.IsCancellationRequested)
        { throw new PdfRenderException(PdfRenderFailure.Timeout); }
        catch (HttpRequestException)
        { throw new PdfRenderException(PdfRenderFailure.ServiceUnavailable); }
        catch (IOException)
        { throw new PdfRenderException(PdfRenderFailure.ServiceUnavailable); }
    }

    private long Validate(PdfRenderRequest request)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.Html) || request.Assets is null || request.Assets.Count > 100)
            throw new PdfRenderException(PdfRenderFailure.InvalidRequest);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "index.html" };
        long size = Encoding.UTF8.GetByteCount(request.Html);
        foreach (var asset in request.Assets)
        {
            if (asset is null || string.IsNullOrWhiteSpace(asset.FileName) || asset.Content is null
                || Encoding.UTF8.GetByteCount(asset.FileName) > 255 || asset.FileName.Contains("..", StringComparison.Ordinal)
                || asset.FileName.IndexOfAny(['/', '\\', ':']) >= 0 || asset.FileName.Any(char.IsControl)
                || !names.Add(asset.FileName))
                throw new PdfRenderException(PdfRenderFailure.InvalidRequest);
            size += asset.Content.LongLength;
        }
        if (size > options.Value.MaxRequestBytes) throw new PdfRenderException(PdfRenderFailure.TooLarge);
        return size;
    }

    private static MultipartFormDataContent CreateMultipart(PdfRenderRequest request)
    {
        var content = new MultipartFormDataContent();
        var html = new ByteArrayContent(Encoding.UTF8.GetBytes(request.Html));
        html.Headers.ContentType = new MediaTypeHeaderValue("text/html") { CharSet = "utf-8" };
        content.Add(html, "files", "index.html");
        foreach (var asset in request.Assets) content.Add(new ByteArrayContent(asset.Content), "files", asset.FileName);
        var page = request.Page ?? new PdfPageOptions();
        content.Add(new StringContent(page.PaperWidth.ToString(CultureInfo.InvariantCulture)), "paperWidth");
        content.Add(new StringContent(page.PaperHeight.ToString(CultureInfo.InvariantCulture)), "paperHeight");
        content.Add(new StringContent(page.MarginTop.ToString(CultureInfo.InvariantCulture)), "marginTop");
        content.Add(new StringContent(page.MarginBottom.ToString(CultureInfo.InvariantCulture)), "marginBottom");
        content.Add(new StringContent(page.MarginLeft.ToString(CultureInfo.InvariantCulture)), "marginLeft");
        content.Add(new StringContent(page.MarginRight.ToString(CultureInfo.InvariantCulture)), "marginRight");
        content.Add(new StringContent(page.PrintBackground ? "true" : "false"), "printBackground");
        content.Add(new StringContent(page.Landscape ? "true" : "false"), "landscape");
        return content;
    }
}
