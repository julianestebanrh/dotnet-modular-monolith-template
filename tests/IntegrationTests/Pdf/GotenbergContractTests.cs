using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using ModularMonolith.Shared.Application.Ports;
using ModularMonolith.Shared.Infrastructure.Extensions;

namespace ModularMonolith.IntegrationTests.Pdf;

public sealed class GotenbergFixture : IAsyncLifetime
{
    private readonly IContainer _container = new ContainerBuilder("gotenberg/gotenberg:8.38.1-chromium@sha256:5da4ab7b8fe7326537369e17b661be765d9a2887f77722faacdbe6d55812fb96")
        .WithPortBinding(3000, true)
        .WithExtraHost("host.docker.internal", "host-gateway")
        // Assets are uploaded: Chromium never needs network access or JavaScript.
        .WithCommand("gotenberg", "--api-timeout=60s", "--chromium-deny-private-ips=true", "--chromium-deny-public-ips=true", "--chromium-disable-javascript=true")
        .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(r => r.ForPort(3000).ForPath("/health").ForStatusCode(HttpStatusCode.OK)))
        .Build();

    public async Task InitializeAsync() => await _container.StartAsync(); // Startup failure must fail, not skip, the suite.
    public async Task DisposeAsync() => await _container.DisposeAsync();

    public ServiceProvider CreateProvider()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Pdf:Gotenberg:BaseUrl"] = $"http://{_container.Hostname}:{_container.GetMappedPublicPort(3000)}"
        }).Build();
        var provider = new ServiceCollection().AddLogging().AddPdfRendering(config, ConfigurePdfHttpClient).BuildServiceProvider();
        provider.GetRequiredService<IStartupValidator>().Validate();
        return provider;
    }

#pragma warning disable EXTEXP0001 // Match the host's per-client opt-out of default timeouts and retries.
    internal static void ConfigurePdfHttpClient(IHttpClientBuilder builder) => builder.RemoveAllResilienceHandlers();
#pragma warning restore EXTEXP0001

    public async Task VerifyHostReachability(string url)
    {
        // curl bypasses Chromium's network policy: a successful positive control proves that a zero
        // request count during rendering is policy enforcement, not an unreachable host listener.
        var probe = await _container.ExecAsync(["curl", "--fail", "--silent", "--max-time", "5", url]);
        Assert.True(probe.ExitCode == 0, $"Container-to-host positive control failed: {probe.Stderr}");
    }
}

#pragma warning disable CA1711 // xUnit collection naming convention.
[CollectionDefinition("Pdf")]
public sealed class PdfCollection : ICollectionFixture<GotenbergFixture>;
#pragma warning restore CA1711

[Collection("Pdf")]
public sealed partial class GotenbergContractTests(GotenbergFixture fixture)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RendersUploadedCssPngUnicodeAndExpectedPageCount(bool longContent)
    {
        var html = "<html><head><meta charset='utf-8'><link rel='stylesheet' href='style.css'></head><body><h1>Julián Muñoz 山田</h1><img src='pixel.png'>"
            + (longContent ? string.Concat(Enumerable.Repeat("<section>Julián Muñoz 山田</section>", 4)) : "<p>Short content</p>") + "</body></html>";
        using var provider = fixture.CreateProvider();
        await using var pdf = await provider.GetRequiredService<IPdfRenderer>().RenderAsync(new(html,
        [
            new("style.css", Encoding.UTF8.GetBytes("body { color: #123456; } section { break-before: page; height: 100px; }")),
            new("pixel.png", Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jRZkAAAAASUVORK5CYII="))
        ]));
        var content = await Read(pdf);
        Assert.True(content.AsSpan().StartsWith("%PDF-"u8));
        Assert.True(content.Length > 1024);
        var pages = PageObjects().Count(Encoding.Latin1.GetString(content));
        Assert.Equal(longContent ? 5 : 1, pages);
    }

    [Fact]
    public async Task MissingAssetStillRenders()
    {
        using var provider = fixture.CreateProvider();
        await using var pdf = await provider.GetRequiredService<IPdfRenderer>().RenderAsync(new("<p>Missing asset</p><img src='missing.png'>", []));
        Assert.True((await Read(pdf)).AsSpan().StartsWith("%PDF-"u8));
    }

    [Fact]
    public async Task ChromiumCannotContactReachableHostForImagesStylesOrJavaScript()
    {
        using var portReservation = new TcpListener(IPAddress.Loopback, 0);
        portReservation.Start();
        var port = ((IPEndPoint)portReservation.LocalEndpoint).Port;
        portReservation.Stop();
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://*:{port}/");
        listener.Start();
        var requests = 0;
        var probes = 0;
        async Task Listen()
        {
            try
            {
                while (listener.IsListening)
                {
                    var context = await listener.GetContextAsync();
                    if (context.Request.RawUrl == "/probe") Interlocked.Increment(ref probes);
                    else Interlocked.Increment(ref requests);
                    context.Response.StatusCode = 200;
                    context.Response.Close();
                }
            }
            catch (HttpListenerException) when (!listener.IsListening) { }
            catch (ObjectDisposedException) when (!listener.IsListening) { }
        }
        var listening = Listen();
        try
        {
            var host = $"http://host.docker.internal:{port}";
            await fixture.VerifyHostReachability(host + "/probe");
            Assert.Equal(1, Volatile.Read(ref probes));
            using var provider = fixture.CreateProvider();
            await using var pdf = await provider.GetRequiredService<IPdfRenderer>().RenderAsync(new(
                $"<html><head><link rel='stylesheet' href='{host}/style.css'></head><body><img src='{host}/pixel.png'><script>fetch('{host}/script')</script><p>Network blocked</p></body></html>", []));
            Assert.True((await Read(pdf)).AsSpan().StartsWith("%PDF-"u8));
            Assert.Equal(0, Volatile.Read(ref requests));
        }
        finally
        {
            listener.Stop();
            await listening;
        }
    }

    [Fact]
    public async Task InvalidAssetRejectedWithoutNetwork()
    {
        var handler = new CountingHandler();
        var services = new ServiceCollection().AddLogging();
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Pdf:Gotenberg:BaseUrl"] = "http://unused.invalid" }).Build();
        services.AddPdfRendering(config, GotenbergFixture.ConfigurePdfHttpClient);
        services.AddHttpClient(nameof(IPdfRenderer)).ConfigurePrimaryHttpMessageHandler(() => handler);
        using var provider = services.BuildServiceProvider();
        var ex = await Assert.ThrowsAsync<PdfRenderException>(() => provider.GetRequiredService<IPdfRenderer>().RenderAsync(new("<p>test</p>", [new("../bad", [1])])));
        Assert.Equal(PdfRenderFailure.InvalidRequest, ex.Failure);
        Assert.Equal(0, handler.Calls);
    }

    [Fact(Skip = "Gotenberg 8.38.1 returns 5xx, not 4xx, for negative paper width. Typed renderer requests cannot express malformed form fields; 4xx mapping is covered by unit tests.")]
    public async Task GotenbergRejectsUnsupportedPaperWidthThroughRenderer()
    {
        using var provider = fixture.CreateProvider();
        var ex = await Assert.ThrowsAsync<PdfRenderException>(() => provider.GetRequiredService<IPdfRenderer>().RenderAsync(new("<p>test</p>", [], new PdfPageOptions(PaperWidth: -1))));
        Assert.Equal(PdfRenderFailure.Rejected, ex.Failure);
        Assert.Equal("PDF rendering failed: Rejected.", ex.Message);
    }

    private static async Task<byte[]> Read(Stream stream)
    {
        Assert.Equal(0, stream.Position);
        using var copy = new MemoryStream();
        await stream.CopyToAsync(copy);
        return copy.ToArray();
    }

    [GeneratedRegex(@"/Type\s*/Page\b")]
    private static partial Regex PageObjects();

    private sealed class CountingHandler : HttpMessageHandler
    {
        public int Calls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            throw new InvalidOperationException("Invalid assets must not send HTTP requests.");
        }
    }
}
