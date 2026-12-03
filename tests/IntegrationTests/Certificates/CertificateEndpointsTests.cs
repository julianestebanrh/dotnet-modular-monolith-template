using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModularMonolith.IntegrationTests.Infrastructure;
using ModularMonolith.Modules.Certificates.Features.CreateCertificate;
using ModularMonolith.Modules.Certificates.Features.GetCertificate;
using ModularMonolith.Modules.Certificates.Infrastructure.Persistence;
using ModularMonolith.Modules.Certificates.Pdf;
using ModularMonolith.Shared.Application.Ports;
using ModularMonolith.Modules.Identity.Infrastructure.Auth;
using ModularMonolith.Shared.Contracts.Events;

namespace ModularMonolith.IntegrationTests.Certificates;

[Collection("Integration")]
public sealed class CertificateEndpointsTests(IntegrationTestFixture fixture)
{
    [Fact]
    public async Task Create_PersistsOwnerSnapshotAndExactlyOneGenerationRequest_AndStatusIsRequested()
    {
        var user = NewUser();
        var before = TimeProvider.System.GetUtcNow().UtcDateTime;
        using var response = await Send(HttpMethod.Post, "api/v1/certificates", user.Token,
            new { recipientName = "Ada Lovelace", title = "Achievement", userId = Guid.NewGuid(), requesterEmail = "spoof@example.com" });

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var created = await response.Content.ReadFromJsonAsync<CreateCertificateResponse>();
        created.Should().NotBeNull();
        created!.CertificateId.Should().NotBeEmpty();
        response.Headers.Location.Should().Be(new Uri($"/api/v1/certificates/{created.CertificateId}", UriKind.Relative));

        using var scope = fixture.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CertificatesModuleDbContext>();
        var certificate = await db.Certificates.IgnoreQueryFilters(["UserIsolation"]).AsNoTracking().SingleAsync(c => c.Id == created.CertificateId);
        certificate.UserId.Should().Be(user.Id);
        certificate.RequesterEmail.Should().Be(user.Email);
        certificate.RecipientName.Should().Be("Ada Lovelace");
        certificate.Title.Should().Be("Achievement");
        certificate.CreatedAt.Should().BeOnOrAfter(before);
        var messages = await db.OutboxMessages.AsNoTracking().Where(m => m.Type == "files.generation-requested").ToListAsync();
        var message = messages.Where(m => JsonSerializer.Deserialize<FileGenerationRequestedEvent>(m.Content)!.OwnerId == created.CertificateId.ToString())
            .Should().ContainSingle().Subject;
        JsonSerializer.Deserialize<FileGenerationRequestedEvent>(message.Content).Should().Be(new FileGenerationRequestedEvent(
            "certificates", "certificate", created.CertificateId.ToString(), "certificate", $"certificate:{created.CertificateId}"));

        using var status = await Send(HttpMethod.Get, $"api/v1/certificates/{created.CertificateId}", user.Token);
        status.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await status.Content.ReadFromJsonAsync<GetCertificateResponse>();
        body.Should().Be(new GetCertificateResponse(created.CertificateId, "Requested", "Achievement", "Ada Lovelace", certificate.CreatedAt));
        var json = await status.Content.ReadAsStringAsync();
        json.Should().NotContain(user.Email).And.NotContain("requesterEmail").And.NotContain("userId");
    }

    [Fact]
    public async Task PdfProvider_ResolvesBothPortsToOneScopedInstanceAndReadsPersistedSnapshotWithoutCaller()
    {
        var user = NewUser();
        using var create = await Send(HttpMethod.Post, "api/v1/certificates", user.Token,
            new { recipientName = "Ada Lovelace", title = "Achievement" });
        create.StatusCode.Should().Be(HttpStatusCode.Created);
        var created = await create.Content.ReadFromJsonAsync<CreateCertificateResponse>();
        using var scope = fixture.CreateScope();
        var services = scope.ServiceProvider;
        var typed = services.GetRequiredService<IPdfModelProvider<CertificateModel>>();
        var bridge = services.GetServices<IPdfModelProvider>().Single(p => p.TemplateKey == "certificate");
        bridge.Should().BeSameAs(typed);
        var template = services.GetServices<IPdfTemplate>().Single(t => t.Key == "certificate");
        template.ModelType.Should().Be<CertificateModel>();
        template.OwnerModule.Should().Be("certificates");
        var db = services.GetRequiredService<CertificatesModuleDbContext>();
        var certificate = await db.Certificates.IgnoreQueryFilters(["UserIsolation"]).AsNoTracking().SingleAsync(c => c.Id == created!.CertificateId);
        var request = new PdfModelRequest("certificate", certificate.Id.ToString(), $"certificate:{certificate.Id}");

        var first = await typed.GetModelAsync(request, CancellationToken.None);
        var second = await bridge.GetModelAsync(request, CancellationToken.None);

        first.IsError.Should().BeFalse();
        first.Value.Should().Be(new CertificateModel("Ada Lovelace", "Achievement",
            certificate.CreatedAt.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)));
        second.Value.Should().Be(first.Value);
        db.ChangeTracker.Entries().Should().BeEmpty();
    }

    [Fact]
    public async Task Status_OtherUserAndUnknownIdReturnIdentical404()
    {
        var owner = NewUser();
        var other = NewUser();
        using var create = await Send(HttpMethod.Post, "api/v1/certificates", owner.Token,
            new { recipientName = "Ada", title = "Achievement" });
        create.StatusCode.Should().Be(HttpStatusCode.Created);
        var created = await create.Content.ReadFromJsonAsync<CreateCertificateResponse>();

        using var foreign = await Send(HttpMethod.Get, $"api/v1/certificates/{created!.CertificateId}", other.Token);
        using var unknown = await Send(HttpMethod.Get, $"api/v1/certificates/{Guid.NewGuid()}", other.Token);

        foreign.StatusCode.Should().Be(HttpStatusCode.NotFound);
        unknown.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await foreign.Content.ReadAsStringAsync()).Should().Be(await unknown.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("POST")]
    [InlineData("GET")]
    public async Task Anonymous_Returns401WithoutPersisting(string method)
    {
        using var scope = fixture.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CertificatesModuleDbContext>();
        var before = await db.Certificates.IgnoreQueryFilters(["UserIsolation"]).CountAsync();
        var outboxBefore = await db.OutboxMessages.CountAsync();
        using var response = await Send(new HttpMethod(method), method == "POST" ? "api/v1/certificates" : $"api/v1/certificates/{Guid.NewGuid()}",
            null, method == "POST" ? new { recipientName = "Ada", title = "Achievement" } : null);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await db.Certificates.IgnoreQueryFilters(["UserIsolation"]).CountAsync()).Should().Be(before);
        (await db.OutboxMessages.CountAsync()).Should().Be(outboxBefore);
    }

    [Theory]
    [InlineData("", "Achievement")]
    [InlineData("Ada", "")]
    public async Task Create_InvalidInputReturns400WithoutPersisting(string recipientName, string title)
    {
        var user = NewUser();
        using var scope = fixture.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CertificatesModuleDbContext>();
        var before = await db.Certificates.IgnoreQueryFilters(["UserIsolation"]).CountAsync();
        var outboxBefore = await db.OutboxMessages.CountAsync();

        using var response = await Send(HttpMethod.Post, "api/v1/certificates", user.Token, new { recipientName, title });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await db.Certificates.IgnoreQueryFilters(["UserIsolation"]).CountAsync()).Should().Be(before);
        (await db.OutboxMessages.CountAsync()).Should().Be(outboxBefore);
    }

    // Like IntegrationTestFixture.GenerateAdminToken, issue a signed token directly: login is not test setup.
    private (Guid Id, string Email, string Token) NewUser()
    {
        using var scope = fixture.CreateScope();
        var id = Guid.NewGuid();
        var email = $"certificate-{id:N}@example.com";
        var jwt = scope.ServiceProvider.GetRequiredService<IJwtService>();
        return (id, email, jwt.GenerateAccessToken(id, email, [], roles: []));
    }

    private async Task<HttpResponseMessage> Send(HttpMethod method, string url, string? token, object? body = null)
    {
        using var request = new HttpRequestMessage(method, url);
        if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null) request.Content = JsonContent.Create(body);
        return await fixture.Client.SendAsync(request);
    }
}
