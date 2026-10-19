using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Hosting;
using ModularMonolith.Api.Infrastructure;
using Microsoft.Extensions.Options;
using ModularMonolith.Shared.Application.Ports;
using ModularMonolith.Shared.Infrastructure.Extensions;

namespace ModularMonolith.UnitTests.Pdf;

public sealed class PdfRendererTests
{
    private const string PrivateContent = "private-html-or-response";
    private static PdfRenderRequest Request => new("<p>Julián 山田</p>", []);

    [Fact]
    public async Task MultipartIncludesHtmlAssetsPageFieldsAndFreshTrace()
    {
        var traces = new HashSet<string>();
        var handler = new Stub(async (request, ct) =>
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("http://gotenberg/forms/chromium/convert/html", request.RequestUri!.AbsoluteUri);
            Assert.True(Guid.TryParse(request.Headers.GetValues("Gotenberg-Trace").Single(), out _));
            Assert.True(traces.Add(request.Headers.GetValues("Gotenberg-Trace").Single()));
            var parts = Assert.IsType<MultipartFormDataContent>(request.Content).ToArray();
            var files = parts.Where(p => p.Headers.ContentDisposition!.Name!.Trim('"') == "files").ToArray();
            Assert.Equal(2, files.Length);
            Assert.Equal("index.html", files[0].Headers.ContentDisposition!.FileName!.Trim('"'));
            Assert.Equal(Request.Html, await files[0].ReadAsStringAsync(ct));
            Assert.Equal("style.css", files[1].Headers.ContentDisposition!.FileName!.Trim('"'));
            Assert.Equal("body{}", await files[1].ReadAsStringAsync(ct));
            var fields = new Dictionary<string, string>();
            foreach (var part in parts.Except(files)) fields.Add(part.Headers.ContentDisposition!.Name!.Trim('"'), await part.ReadAsStringAsync(ct));
            Assert.Equal(new Dictionary<string, string> { ["paperWidth"] = "8.27", ["paperHeight"] = "11.7", ["marginTop"] = "0.5", ["marginBottom"] = "0.5", ["marginLeft"] = "0.5", ["marginRight"] = "0.5", ["printBackground"] = "true", ["landscape"] = "false" }, fields);
            return Pdf();
        });
        using var provider = Provider(handler);
        for (var i = 0; i < 2; i++)
        {
            await using var stream = await provider.GetRequiredService<IPdfRenderer>().RenderAsync(Request with { Assets = [new("style.css", Encoding.UTF8.GetBytes("body{}"))] });
            Assert.Equal(0, stream.Position);
            Assert.Equal("%PDF-test", await new StreamReader(stream).ReadToEndAsync());
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("../a")]
    [InlineData("a..b")]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    [InlineData("index.html")]
    [InlineData("INDEX.HTML")]
    [InlineData("a\n.css")]
    [InlineData("https:asset")]
    public Task InvalidAssetNamesNeverSend(string name) => Invalid(Request with { Assets = [new(name, [1])] });

    [Fact]
    public async Task InvalidShapeAndAssetCountNeverSend()
    {
        await Invalid(Request with { Html = " " });
        await Invalid(Request with { Assets = [new(new string('a', 256), [1])] });
        await Invalid(Request with { Assets = [new("a", [1]), new("a", [2])] });
        await Invalid(Request with { Assets = Enumerable.Range(0, 101).Select(i => new PdfAsset($"{i}.css", [])).ToArray() });
    }

    private static async Task Invalid(PdfRenderRequest request)
    {
        var handler = new Stub((_, _) => Task.FromResult(Pdf()));
        using var provider = Provider(handler);
        var ex = await Assert.ThrowsAsync<PdfRenderException>(() => provider.GetRequiredService<IPdfRenderer>().RenderAsync(request));
        Assert.Equal(PdfRenderFailure.InvalidRequest, ex.Failure);
        Assert.Equal(0, handler.Calls);
    }

    [Theory]
    [InlineData(400, PdfRenderFailure.Rejected)]
    [InlineData(422, PdfRenderFailure.Rejected)]
    [InlineData(500, PdfRenderFailure.ServiceUnavailable)]
    [InlineData(503, PdfRenderFailure.ServiceUnavailable)]
    [InlineData(302, PdfRenderFailure.Rejected)]
    public async Task StatusMappingIsSafeAndNeverRetries(int status, PdfRenderFailure failure)
    {
        var log = new CaptureLogs();
        var handler = new Stub((_, _) => Task.FromResult(new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(PrivateContent) }));
        using var provider = Provider(handler, logs: log, inheritedResilience: true);
        var ex = await Assert.ThrowsAsync<PdfRenderException>(() => provider.GetRequiredService<IPdfRenderer>().RenderAsync(new(PrivateContent, [])));
        Assert.Equal(failure, ex.Failure);
        Assert.Equal($"PDF rendering failed: {failure}.", ex.Message);
        Assert.Null(ex.InnerException);
        Assert.Equal(1, handler.Calls);
        Assert.DoesNotContain(PrivateContent, string.Join(" ", log.Messages), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("application/json", "%PDF-test")]
    [InlineData("application/pdf", "not-pdf")]
    [InlineData("application/pdf", "%PDF")]
    public async Task RejectsInvalidResponse(string type, string bytes)
    {
        using var provider = Provider(new Stub((_, _) => Task.FromResult(Pdf(bytes, type))));
        var ex = await Assert.ThrowsAsync<PdfRenderException>(() => provider.GetRequiredService<IPdfRenderer>().RenderAsync(Request));
        Assert.Equal(PdfRenderFailure.Rejected, ex.Failure);
    }

    [Fact]
    public async Task RequestCapUsesUtf8AndAssetsAndAllowsExactBoundary()
    {
        var handler = new Stub((_, _) => Task.FromResult(Pdf()));
        using var provider = Provider(handler, new() { ["MaxRequestBytes"] = "4" });
        var renderer = provider.GetRequiredService<IPdfRenderer>();
        await using var valid = await renderer.RenderAsync(new("é", [new("a", [1, 2])]));
        var ex = await Assert.ThrowsAsync<PdfRenderException>(() => renderer.RenderAsync(new("é", [new("a", [1, 2, 3])])));
        Assert.Equal(PdfRenderFailure.TooLarge, ex.Failure);
        Assert.Equal(1, handler.Calls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ResponseCapWorksWithAndWithoutContentLength(bool lengthKnown)
    {
        var handler = new Stub((_, _) =>
        {
            var response = Pdf();
            if (!lengthKnown)
            {
                response.Content = new StreamContent(new ForwardOnly(Encoding.ASCII.GetBytes("%PDF-test")));
                response.Content.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
            }
            return Task.FromResult(response);
        });
        using var provider = Provider(handler, new() { ["MaxPdfBytes"] = "9" });
        await using var valid = await provider.GetRequiredService<IPdfRenderer>().RenderAsync(Request);
        using var small = Provider(handler, new() { ["MaxPdfBytes"] = "8" });
        var ex = await Assert.ThrowsAsync<PdfRenderException>(() => small.GetRequiredService<IPdfRenderer>().RenderAsync(Request));
        Assert.Equal(PdfRenderFailure.TooLarge, ex.Failure);
    }

    [Fact]
    public async Task ConnectionErrorsAreSafe()
    {
        using var provider = Provider(new Stub((_, _) => throw new HttpRequestException(PrivateContent)));
        var ex = await Assert.ThrowsAsync<PdfRenderException>(() => provider.GetRequiredService<IPdfRenderer>().RenderAsync(Request));
        Assert.Equal(PdfRenderFailure.ServiceUnavailable, ex.Failure);
        Assert.DoesNotContain(PrivateContent, ex.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task CallerCancellationPropagatesUnchanged()
    {
        using var cts = new CancellationTokenSource();
        var expected = new OperationCanceledException(PrivateContent, cts.Token);
        using var provider = Provider(new Stub((_, _) => { cts.Cancel(); throw expected; }));
        var actual = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => provider.GetRequiredService<IPdfRenderer>().RenderAsync(Request, cts.Token));
        // HttpClient wraps a handler cancellation with its linked token. The renderer must not
        // translate or sanitize that caller cancellation into a PdfRenderException.
        Assert.Same(expected, actual.InnerException);
    }

    [Fact]
    public async Task CancellationNotRaisedByDeadlineIsNotMappedToTimeout()
    {
        using var provider = Provider(new Stub((_, _) => throw new OperationCanceledException(PrivateContent)));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => provider.GetRequiredService<IPdfRenderer>().RenderAsync(Request));
    }

    [Fact]
    public async Task ConfiguredTimeoutMapsToTimeoutWithoutRetry()
    {
        var handler = new Stub(async (_, ct) => { await Task.Delay(Timeout.InfiniteTimeSpan, ct); return Pdf(); });
        using var provider = Provider(handler, new() { ["TimeoutSeconds"] = "1" }, inheritedResilience: true);
        var ex = await Assert.ThrowsAsync<PdfRenderException>(() => provider.GetRequiredService<IPdfRenderer>().RenderAsync(Request));
        Assert.Equal(PdfRenderFailure.Timeout, ex.Failure);
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task ConfiguredTimeoutAlsoCoversBodyStreaming()
    {
        var handler = new Stub((_, _) =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new StalledBody()) };
            response.Content.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
            return Task.FromResult(response);
        });
        var logs = new CaptureLogs();
        using var provider = Provider(handler, new() { ["TimeoutSeconds"] = "1" }, logs, inheritedResilience: true);
        var ex = await Assert.ThrowsAsync<PdfRenderException>(() => provider.GetRequiredService<IPdfRenderer>().RenderAsync(new(PrivateContent, [])));
        Assert.Equal(PdfRenderFailure.Timeout, ex.Failure);
        Assert.Equal("PDF rendering failed: Timeout.", ex.Message);
        Assert.Null(ex.InnerException);
        Assert.Equal(1, handler.Calls);
        Assert.DoesNotContain(PrivateContent, string.Join(" ", logs.Messages), StringComparison.Ordinal);
    }

    [Fact]
    public async Task RenderLongerThanGlobalTenSecondAttemptSucceeds()
    {
        var handler = new Stub(async (_, ct) => { await Task.Delay(TimeSpan.FromSeconds(11), ct); return Pdf(); });
        using var provider = Provider(handler, inheritedResilience: true);
        await using var pdf = await provider.GetRequiredService<IPdfRenderer>().RenderAsync(Request);
        Assert.Equal(9, pdf.Length);
        Assert.Equal(1, handler.Calls);
    }

    [Theory]
    [InlineData("BaseUrl", "ftp://private.invalid")]
    [InlineData("BaseUrl", "http://user:secret@private.invalid")]
    [InlineData("BaseUrl", "http://private.invalid?secret=value")]
    [InlineData("BaseUrl", "http://private.invalid#secret")]
    [InlineData("BaseUrl", "")]
    [InlineData("TimeoutSeconds", "0")]
    [InlineData("TimeoutSeconds", "301")]
    [InlineData("MaxRequestBytes", "0")]
    [InlineData("MaxPdfBytes", "0")]
    public void InvalidOptionsFailStartupSafely(string key, string value)
    {
        using var provider = Provider(new Stub((_, _) => Task.FromResult(Pdf())), new() { [key] = value }, validate: false);
        var ex = Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IStartupValidator>().Validate());
        Assert.DoesNotContain("secret", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void MissingBaseUrlRegistersNothing()
    {
        var services = new ServiceCollection();
        services.AddPdfRendering(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Pdf:Gotenberg:TimeoutSeconds"] = "1" }).Build(), ConfigurePdfHttpClient);
        Assert.Empty(services);
    }

    [Fact]
    public void RequiredHostCallbackConfiguresBothClients()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Pdf:Gotenberg:BaseUrl"] = "http://gotenberg"
        }).Build();
        var clients = new List<string>();
        var services = new ServiceCollection().AddLogging();
        services.AddPdfRendering(config, builder =>
        {
            clients.Add(builder.Name);
            ConfigurePdfHttpClient(builder);
        });
        Assert.Equal([nameof(IPdfRenderer), "GotenbergHealth"], clients);
        using var provider = services.BuildServiceProvider();
        using var renderer = provider.GetRequiredService<IHttpClientFactory>().CreateClient(nameof(IPdfRenderer));
        Assert.Equal(Timeout.InfiniteTimeSpan, renderer.Timeout);
        Assert.Throws<ArgumentNullException>(() => services.AddPdfRendering(config, null!));
    }

    [Fact]
    public async Task HostAlsoRemovesRetriesFromHealthClient()
    {
        var handler = new Stub((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)));
        using var provider = Provider(handler, inheritedResilience: true);
        var report = await provider.GetRequiredService<HealthCheckService>().CheckHealthAsync(r => r.Name == "gotenberg");
        Assert.Equal(HealthStatus.Degraded, report.Status);
        Assert.Equal(1, handler.Calls);
    }

    [Theory]
    [InlineData(200, HealthStatus.Healthy)]
    [InlineData(503, HealthStatus.Degraded)]
    [InlineData(400, HealthStatus.Degraded)]
    [InlineData(0, HealthStatus.Degraded)]
    public async Task HealthChecksAreReadyOnlyAndSafe(int status, HealthStatus expected)
    {
        using var provider = Provider(new Stub((request, _) =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("/health", request.RequestUri!.AbsolutePath);
            if (status == 0) throw new HttpRequestException(PrivateContent);
            return Task.FromResult(new HttpResponseMessage((HttpStatusCode)status));
        }));
        var registrations = provider.GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value.Registrations;
        var registration = Assert.Single(registrations);
        Assert.Contains("ready", registration.Tags);
        Assert.Equal(HealthStatus.Degraded, registration.FailureStatus);
        var report = await provider.GetRequiredService<HealthCheckService>().CheckHealthAsync();
        Assert.Equal(expected, report.Status);
        Assert.DoesNotContain(PrivateContent, report.Entries.Single().Value.Description ?? "", StringComparison.Ordinal);
        Assert.Null(report.Entries.Single().Value.Exception);
    }

    private static ServiceProvider Provider(Stub handler, Dictionary<string, string?>? settings = null, CaptureLogs? logs = null, bool inheritedResilience = false, bool validate = true)
    {
        var values = new Dictionary<string, string?> { ["Pdf:Gotenberg:BaseUrl"] = "http://gotenberg" };
        foreach (var pair in settings ?? []) values["Pdf:Gotenberg:" + pair.Key] = pair.Value;
        // Use the actual API registration and ServiceDefaults for timeout/no-retry regressions,
        // not a test-only copy of the host's resilience-removal callback.
        var host = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        var services = host.Services.AddLogging(b => { if (logs is not null) b.AddProvider(logs); });
        host.Configuration.AddInMemoryCollection(values);
        if (inheritedResilience)
        {
            host.AddServiceDefaults();
            services.AddSharedInfrastructure(host.Configuration);
        }
        else
        {
            services.AddPdfRendering(host.Configuration, ConfigurePdfHttpClient);
        }
        services.AddHttpClient(nameof(IPdfRenderer)).ConfigurePrimaryHttpMessageHandler(() => handler);
        services.AddHttpClient("GotenbergHealth").ConfigurePrimaryHttpMessageHandler(() => handler);
        var provider = services.BuildServiceProvider();
        if (validate) provider.GetRequiredService<IStartupValidator>().Validate();
        return provider;
    }

#pragma warning disable EXTEXP0001 // The host must opt these clients out of ServiceDefaults resilience.
    private static void ConfigurePdfHttpClient(IHttpClientBuilder builder) => builder.RemoveAllResilienceHandlers();
#pragma warning restore EXTEXP0001

    private static HttpResponseMessage Pdf(string text = "%PDF-test", string type = "application/pdf")
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Encoding.ASCII.GetBytes(text)) };
        response.Content.Headers.ContentType = new MediaTypeHeaderValue(type);
        return response;
    }

    private sealed class Stub(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        { Calls++; return send(request, cancellationToken); }
    }

    private sealed class StalledBody : MemoryStream
    {
        public override bool CanSeek => false;
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return 0;
        }
    }

    private sealed class ForwardOnly(byte[] bytes) : MemoryStream(bytes)
    {
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
    }

    private sealed class CaptureLogs : ILoggerProvider, ILogger
    {
        public List<string> Messages { get; } = [];
        public ILogger CreateLogger(string categoryName) => this;
        public void Dispose() { }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) => Messages.Add(formatter(state, exception));
    }
}
