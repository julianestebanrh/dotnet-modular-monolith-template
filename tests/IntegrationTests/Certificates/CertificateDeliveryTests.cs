using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using ErrorOr;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ModularMonolith.IntegrationTests.Files;
using ModularMonolith.IntegrationTests.Infrastructure;
using ModularMonolith.Modules.Certificates.Domain;
using ModularMonolith.Modules.Certificates.Domain.Enums;
using ModularMonolith.Modules.Certificates.Features.CreateCertificate;
using ModularMonolith.Modules.Certificates.Infrastructure.Persistence;
using ModularMonolith.Modules.Identity.Infrastructure.Auth;
using ModularMonolith.Modules.Notifications.Application;
using ModularMonolith.Shared.Application.Ports;
using ModularMonolith.Shared.Contracts.Events;
using ModularMonolith.Shared.Infrastructure.Outbox;

namespace ModularMonolith.IntegrationTests.Certificates;

[Collection("Integration")]
public sealed class CertificateDeliveryTests(IntegrationTestFixture fixture)
{
    private static readonly byte[] Pdf = "%PDF-1.7\n1 0 obj <</Type /Catalog>> endobj\n%%EOF"u8.ToArray();

    [Fact]
    public async Task FullPipeline_ReadiesCertificate_EmailsExactlyOneAttachment_AndOwnerDownloadsExactBytes()
    {
        using var host = new PipelineHost(fixture, renderer: new CertificateRenderer());
        using var client = ((TestServer)host.Services.GetRequiredService<IServer>()).CreateClient();
        var owner = NewUser(host.Services);
        var id = await Create(client, owner.Token);
        await Complete(host, id, CertificateStatus.Ready);
        var sender = (FakeEmailSender)host.Services.GetRequiredService<IEmailSender>();
        await PollHelper.WaitUntilAsync(async () =>
        {
            await host.Dispatch();
            return sender.Messages.Any(e => e.To == owner.Email);
        }, timeout: TimeSpan.FromSeconds(30));

        // Re-deliver a separate Ready event, not merely the same Inbox message.
        using (var scope = host.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CertificatesModuleDbContext>();
            var certificate = await db.Certificates.IgnoreQueryFilters(["UserIsolation"]).AsNoTracking().SingleAsync(c => c.Id == id);
            db.OutboxMessages.Add(OutboxMessage.Create(new FileReadyEvent(certificate.FileId!.Value,
                "certificates", "certificate", id.ToString(), $"certificate:{id}", "application/pdf", Pdf.Length),
                TimeProvider.System.GetUtcNow().UtcDateTime));
            await db.SaveChangesAsync();
        }
        await host.Dispatch();
        var email = sender.Messages.Should().ContainSingle(e => e.To == owner.Email).Subject;
        email.Subject.Should().Be("Your certificate is ready");
        email.TextBody.Should().Contain($"http://localhost/api/v1/certificates/{id}/download");
        var attachment = email.Attachments.Should().ContainSingle().Subject;
        attachment.Content.Should().Equal(Pdf);
        attachment.ContentType.Should().Be("application/pdf");
        attachment.FileName.Should().Be("certificate.pdf");

        using var download = await Send(client, HttpMethod.Get, $"api/v1/certificates/{id}/download", owner.Token);
        download.StatusCode.Should().Be(HttpStatusCode.OK);
        download.Content.Headers.ContentType!.MediaType.Should().Be("application/pdf");
        download.Content.Headers.GetValues("Content-Disposition").Should().Equal("attachment; filename=\"certificate.pdf\"");
        (await download.Content.ReadAsByteArrayAsync()).Should().Equal(Pdf);
        await AssertAccessDenied(client, host.Services, id);
    }

    [Fact]
    public async Task Download_RequestedReturnsGeneric409_AndForeignUnknownAndAnonymousAreRejected()
    {
        using var host = new PipelineHost(fixture, renderer: new CertificateRenderer());
        using var client = ((TestServer)host.Services.GetRequiredService<IServer>()).CreateClient();
        var owner = NewUser(host.Services);
        var id = await Create(client, owner.Token);

        using var response = await Send(client, HttpMethod.Get, $"api/v1/certificates/{id}/download", owner.Token);

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await response.Content.ReadAsStringAsync()).Should().Be(
            "{\"type\":\"https://errors.modularmonolith.dev/conflict\",\"title\":\"Certificate is not ready.\",\"status\":409}");
        await AssertAccessDenied(client, host.Services, id);
    }

    [Fact]
    public async Task RendererFailure_MarksCertificateFailed_WithoutDocumentEmail()
    {
        using var host = new PipelineHost(fixture, renderer: new CertificateRenderer(fail: true));
        using var client = ((TestServer)host.Services.GetRequiredService<IServer>()).CreateClient();
        var owner = NewUser(host.Services);
        var id = await Create(client, owner.Token);

        await Complete(host, id, CertificateStatus.Failed);
        await host.Dispatch();

        ((FakeEmailSender)host.Services.GetRequiredService<IEmailSender>()).Messages.Should().NotContain(e => e.To == owner.Email);
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CertificatesModuleDbContext>();
        (await db.Certificates.IgnoreQueryFilters(["UserIsolation"]).AsNoTracking().SingleAsync(c => c.Id == id)).FileId.Should().BeNull();
        (await db.OutboxMessages.Where(m => m.Type == "notifications.document-email-requested")
            .Select(m => m.Content).ToListAsync()).Should().NotContain(content => content.Contains(owner.Email));
        using var download = await Send(client, HttpMethod.Get, $"api/v1/certificates/{id}/download", owner.Token);
        download.StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [Theory]
    [InlineData("success")]
    [InlineData("error")]
    [InlineData("exception")]
    public async Task Download_DisposesStream_AndFileAccessFailuresHaveIdenticalGeneric500(string scenario)
    {
        using var access = new DownloadAccess(scenario);
        using var factory = fixture.Factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IFileAccess>();
            services.AddSingleton<IFileAccess>(access);
        }));
        using var client = factory.CreateClient();
        Guid id;
        string token;
        using (var scope = factory.Services.CreateScope())
        {
            var userId = Guid.NewGuid();
            var email = $"download-{userId:N}@example.com";
            token = scope.ServiceProvider.GetRequiredService<IJwtService>().GenerateAccessToken(userId, email, [], roles: []);
            var certificate = Certificate.Request(userId, "Ada", "Achievement", email).Value;
            certificate.MarkReady(Guid.NewGuid(), TimeProvider.System.GetUtcNow().UtcDateTime).IsError.Should().BeFalse();
            id = certificate.Id;
            var db = scope.ServiceProvider.GetRequiredService<CertificatesModuleDbContext>();
            db.Certificates.Add(certificate);
            await db.SaveChangesAsync();
        }

        using var response = await Send(client, HttpMethod.Get, $"api/v1/certificates/{id}/download", token);

        if (scenario == "success")
        {
            response.StatusCode.Should().Be(HttpStatusCode.OK);
            (await response.Content.ReadAsByteArrayAsync()).Should().Equal(Pdf);
            access.Stream.Disposed.Should().BeTrue("the stream result must close its owned stream after writing the response");
        }
        else
        {
            response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
            (await response.Content.ReadAsStringAsync()).Should().Be(
                "{\"type\":\"https://errors.modularmonolith.dev/internal\",\"title\":\"An unexpected error occurred\",\"status\":500}");
            response.Content.Headers.Contains("Content-Disposition").Should().BeFalse();
        }
    }

    private static async Task Complete(PipelineHost host, Guid id, CertificateStatus expected)
    {
        Guid? fileId = null;
        await PollHelper.WaitUntilAsync(async () =>
        {
            await host.Dispatch();
            using var scope = host.Services.CreateScope();
            var file = await scope.ServiceProvider.GetRequiredService<IFileAccess>()
                .FindByIdempotencyKeyAsync("certificates", $"certificate:{id}");
            if (file.IsError) return false;
            fileId = file.Value.Id;
            return host.Queue.Jobs.Any(job => (Guid)job.Args[0] == fileId);
        }, timeout: TimeSpan.FromSeconds(30));
        await host.Execute(fileId!.Value);
        await PollHelper.WaitUntilAsync(async () =>
        {
            await host.Dispatch();
            using var scope = host.Services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<CertificatesModuleDbContext>().Certificates
                .IgnoreQueryFilters(["UserIsolation"])
                .AnyAsync(c => c.Id == id && c.Status == expected);
        }, timeout: TimeSpan.FromSeconds(30));
    }

    private static async Task AssertAccessDenied(HttpClient client, IServiceProvider services, Guid id)
    {
        var other = NewUser(services);
        using var foreign = await Send(client, HttpMethod.Get, $"api/v1/certificates/{id}/download", other.Token);
        using var unknown = await Send(client, HttpMethod.Get, $"api/v1/certificates/{Guid.NewGuid()}/download", other.Token);
        using var status = await Send(client, HttpMethod.Get, $"api/v1/certificates/{id}", other.Token);
        foreign.StatusCode.Should().Be(HttpStatusCode.NotFound);
        unknown.StatusCode.Should().Be(HttpStatusCode.NotFound);
        status.StatusCode.Should().Be(HttpStatusCode.NotFound);
        var body = await foreign.Content.ReadAsStringAsync();
        body.Should().Be(await unknown.Content.ReadAsStringAsync()).And.Be(await status.Content.ReadAsStringAsync());
        using var anonymous = await Send(client, HttpMethod.Get, $"api/v1/certificates/{id}/download", null);
        anonymous.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    private static async Task<Guid> Create(HttpClient client, string token)
    {
        using var response = await Send(client, HttpMethod.Post, "api/v1/certificates", token,
            new { recipientName = "Ada Lovelace", title = "Achievement" });
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await response.Content.ReadFromJsonAsync<CreateCertificateResponse>())!.CertificateId;
    }

    private static (string Email, string Token) NewUser(IServiceProvider services)
    {
        using var scope = services.CreateScope();
        var id = Guid.NewGuid();
        var email = $"delivery-{id:N}@example.com";
        return (email, scope.ServiceProvider.GetRequiredService<IJwtService>().GenerateAccessToken(id, email, [], roles: []));
    }

    private static async Task<HttpResponseMessage> Send(HttpClient client, HttpMethod method, string url, string? token, object? body = null)
    {
        using var request = new HttpRequestMessage(method, url);
        if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null) request.Content = JsonContent.Create(body);
        return await client.SendAsync(request);
    }

    private sealed class DownloadAccess(string scenario) : IFileAccess, IDisposable
    {
        public TrackedStream Stream { get; } = new();
        public void Dispose() => Stream.Dispose();
        public Task<ErrorOr<Stream>> OpenReadAsync(string ownerModule, Guid fileId, CancellationToken ct = default) => scenario switch
        {
            "error" => Task.FromResult<ErrorOr<Stream>>(Error.NotFound("private", "private file details")),
            "exception" => throw new IOException("private exception text"),
            _ => Task.FromResult<ErrorOr<Stream>>(Stream)
        };
        public Task<ErrorOr<FileMetadata>> GetMetadataAsync(string ownerModule, Guid fileId, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<ErrorOr<FileMetadata>> FindByIdempotencyKeyAsync(string ownerModule, string idempotencyKey, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<ErrorOr<Uri?>> GetTemporaryUrlAsync(string ownerModule, Guid fileId, TimeSpan lifetime, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    private sealed class TrackedStream() : MemoryStream(Pdf, writable: false)
    {
        public bool Disposed { get; private set; }
        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }
    }

    private sealed class CertificateRenderer(bool fail = false) : IPdfRenderer
    {
        public Task<Stream> RenderAsync(PdfRenderRequest request, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            if (fail) throw new PdfRenderException(PdfRenderFailure.Rejected);
            request.Html.Should().Contain("Ada Lovelace").And.Contain("Achievement");
            return Task.FromResult<Stream>(new MemoryStream(Pdf, writable: false));
        }
    }
}
