using System.Text.Json;
using ErrorOr;
using Microsoft.Extensions.Configuration;
using ModularMonolith.Modules.Certificates.Domain;
using ModularMonolith.Modules.Certificates.Domain.Enums;
using ModularMonolith.Modules.Certificates.EventHandlers;
using ModularMonolith.Modules.Certificates.Features.DownloadCertificate;
using ModularMonolith.Shared.Application.Ports;
using ModularMonolith.Shared.Contracts.Events;
using NSubstitute;
using static ModularMonolith.UnitTests.Certificates.CertificateHandlerTests;

namespace ModularMonolith.UnitTests.Certificates;

public sealed class CertificateDeliveryHandlerTests
{
    private static readonly DateTime Now = new(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData("https://app.example.test")]
    [InlineData("https://app.example.test/")]
    public async Task Ready_UpdatesRequestedAndSavesExactDocumentEmailOnce(string baseUrl)
    {
        var save = new CaptureSave();
        await using var db = Context(save);
        var certificate = NewCertificate();
        db.Attach(certificate);
        db.Certificates = QuerySet([certificate]);
        var handler = new FileReadyEventHandler(db, Configuration(baseUrl), new FixedClock());
        var ready = Ready(certificate);
        var beforeSave = TimeProvider.System.GetUtcNow().UtcDateTime;

        await handler.HandleAsync(ready, CancellationToken.None);

        certificate.Status.Should().Be(CertificateStatus.Ready);
        certificate.FileId.Should().Be(ready.FileId);
        // The base context replaces aggregate time with the persistence audit timestamp.
        certificate.UpdatedAt.Should().BeOnOrAfter(beforeSave).And.BeOnOrBefore(TimeProvider.System.GetUtcNow().UtcDateTime);
        var savedAt = certificate.UpdatedAt;
        save.Calls.Should().Be(1);
        var message = db.OutboxMessages.Local.Should().ContainSingle().Subject;
        message.Type.Should().Be("notifications.document-email-requested");
        message.OccurredOnUtc.Should().Be(Now);
        var email = JsonSerializer.Deserialize<DocumentEmailRequestedEvent>(message.Content)!;
        email.OwnerModule.Should().Be("certificates");
        email.ToEmail.Should().Be(certificate.RequesterEmail);
        email.RecipientName.Should().Be(certificate.RecipientName);
        email.Subject.Should().Be("Your certificate is ready");
        email.Message.Should().Be("Your certificate is ready to download.");
        email.Files.Should().Equal(new EmailFileReference(ready.FileId, "certificate.pdf"));
        email.DownloadUrl.Should().Be($"https://app.example.test/api/v1/certificates/{certificate.Id}/download");
        db.Entry(certificate).State.Should().Be(Microsoft.EntityFrameworkCore.EntityState.Modified,
            "the certificate update and added email are part of the same SaveChanges");

        await handler.HandleAsync(ready, CancellationToken.None);
        await handler.HandleAsync(ready with { FileId = Guid.NewGuid() }, CancellationToken.None);
        save.Calls.Should().Be(1);
        db.OutboxMessages.Local.Should().ContainSingle().Which.Should().BeSameAs(message);
        certificate.FileId.Should().Be(ready.FileId);
        certificate.UpdatedAt.Should().Be(savedAt);
    }

    [Theory]
    [InlineData("foreign-module")]
    [InlineData("foreign-type")]
    [InlineData("foreign-id")]
    [InlineData("malformed-id")]
    [InlineData("ready")]
    [InlineData("failed")]
    public async Task BothCompletionHandlers_IgnoreUnownedMissingOrTerminalCertificatesWithoutSaving(string scenario)
    {
        var save = new CaptureSave();
        await using var db = Context(save);
        var certificate = NewCertificate();
        if (scenario == "ready") certificate.MarkReady(Guid.NewGuid(), Now.AddDays(-1));
        if (scenario == "failed") certificate.MarkFailed(Now.AddDays(-1));
        var before = (certificate.Status, certificate.FileId, certificate.UpdatedAt);
        db.Certificates = QuerySet([certificate]);
        var ready = Ready(certificate);
        ready = scenario switch
        {
            "foreign-module" => ready with { OwnerModule = "Certificates" },
            "foreign-type" => ready with { OwnerType = "other" },
            "foreign-id" => ready with { OwnerId = Guid.NewGuid().ToString() },
            "malformed-id" => ready with { OwnerId = "not-an-id" },
            _ => ready
        };

        await new FileReadyEventHandler(db, Configuration("https://app.example.test"), new FixedClock())
            .HandleAsync(ready, CancellationToken.None);
        await new FileGenerationFailedEventHandler(db, new FixedClock()).HandleAsync(
            new FileGenerationFailedEvent(ready.FileId, ready.OwnerModule, ready.OwnerType, ready.OwnerId, ready.IdempotencyKey,
                "private exception text must not be persisted"), CancellationToken.None);

        (certificate.Status, certificate.FileId, certificate.UpdatedAt).Should().Be(before);
        save.Calls.Should().Be(0);
        db.OutboxMessages.Local.Should().BeEmpty();
        db.ChangeTracker.Entries().Should().BeEmpty();
    }

    [Fact]
    public async Task Ready_RejectsEmptyFileIdWithoutChangingCertificateOrEnqueuingEmail()
    {
        var save = new CaptureSave();
        await using var db = Context(save);
        var certificate = NewCertificate();
        db.Certificates = QuerySet([certificate]);
        var before = certificate.UpdatedAt;

        await new FileReadyEventHandler(db, Configuration("https://app.example.test"), new FixedClock())
            .HandleAsync(Ready(certificate) with { FileId = Guid.Empty }, CancellationToken.None);

        certificate.Status.Should().Be(CertificateStatus.Requested);
        certificate.FileId.Should().BeNull();
        certificate.UpdatedAt.Should().Be(before);
        save.Calls.Should().Be(0);
        db.OutboxMessages.Local.Should().BeEmpty();
    }

    [Fact]
    public async Task Failed_MarksRequestedFailedOnceWithoutEmailOrFailureDetails()
    {
        var save = new CaptureSave();
        await using var db = Context(save);
        var certificate = NewCertificate();
        db.Certificates = QuerySet([certificate]);
        var ready = Ready(certificate);
        var failed = new FileGenerationFailedEvent(ready.FileId, ready.OwnerModule, ready.OwnerType, ready.OwnerId,
            ready.IdempotencyKey, "private exception text");
        var handler = new FileGenerationFailedEventHandler(db, new FixedClock());

        await handler.HandleAsync(failed, CancellationToken.None);
        await handler.HandleAsync(failed, CancellationToken.None);

        certificate.Status.Should().Be(CertificateStatus.Failed);
        certificate.FileId.Should().BeNull();
        certificate.UpdatedAt.Should().Be(Now);
        save.Calls.Should().Be(1);
        db.OutboxMessages.Local.Should().BeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Download_ForeignOrUnknownReturnsStatusNotFoundWithoutCallingFiles(bool foreign)
    {
        var save = new CaptureSave();
        await using var db = Context(save);
        var user = CurrentUser();
        var certificate = NewCertificate();
        certificate.MarkReady(Guid.NewGuid(), Now);
        db.Certificates = QuerySet([certificate]);
        var access = Substitute.For<IFileAccess>();

        var result = await new DownloadCertificateQueryHandler(db, user, access).Handle(
            new DownloadCertificateQuery(foreign ? certificate.Id : Guid.NewGuid()), CancellationToken.None);

        result.Errors.Should().Equal(Error.NotFound("Certificates.NotFound", "Certificate not found."));
        access.ReceivedCalls().Should().BeEmpty();
        save.Calls.Should().Be(0);
        db.ChangeTracker.Entries().Should().BeEmpty();
        db.OutboxMessages.Local.Should().BeEmpty();
        certificate.Status.Should().Be(CertificateStatus.Ready);
    }

    [Theory]
    [InlineData(CertificateStatus.Requested)]
    [InlineData(CertificateStatus.Failed)]
    public async Task Download_NotReadyReturnsGenericConflictWithoutCallingFiles(CertificateStatus status)
    {
        var save = new CaptureSave();
        await using var db = Context(save);
        var user = CurrentUser();
        var certificate = Certificate.Request(user.UserId, "Ada", "Achievement", user.Email).Value;
        if (status == CertificateStatus.Failed) certificate.MarkFailed(Now);
        var before = certificate.UpdatedAt;
        db.Certificates = QuerySet([certificate]);
        var access = Substitute.For<IFileAccess>();

        var result = await new DownloadCertificateQueryHandler(db, user, access)
            .Handle(new DownloadCertificateQuery(certificate.Id), CancellationToken.None);

        result.Errors.Should().Equal(Error.Conflict("Certificates.NotReady", "Certificate is not ready."));
        access.ReceivedCalls().Should().BeEmpty();
        db.ChangeTracker.Entries().Should().BeEmpty();
        save.Calls.Should().Be(0);
        db.OutboxMessages.Local.Should().BeEmpty();
        certificate.Status.Should().Be(status);
        certificate.FileId.Should().BeNull();
        certificate.UpdatedAt.Should().Be(before);
    }

    [Theory]
    [InlineData("success")]
    [InlineData("error")]
    [InlineData("exception")]
    [InlineData("cancel")]
    public async Task Download_OwnerReadyOpensExactReference_AndSanitizesFileFailures(string scenario)
    {
        var save = new CaptureSave();
        await using var db = Context(save);
        var user = CurrentUser();
        var certificate = Certificate.Request(user.UserId, "Ada", "Achievement", user.Email).Value;
        var fileId = Guid.NewGuid();
        certificate.MarkReady(fileId, Now);
        db.Certificates = QuerySet([certificate]);
        var access = Substitute.For<IFileAccess>();
        using var stream = new MemoryStream("%PDF-1.7"u8.ToArray());
        using var cancellation = new CancellationTokenSource();
        var ct = cancellation.Token;
        access.OpenReadAsync("certificates", fileId, ct).Returns(_ => scenario switch
        {
            "error" => Task.FromResult<ErrorOr<Stream>>(Error.NotFound("private", "private details")),
            "exception" => throw new IOException("private details"),
            "cancel" => throw new OperationCanceledException(ct),
            _ => Task.FromResult<ErrorOr<Stream>>(stream)
        });
        if (scenario == "cancel") cancellation.Cancel();
        var handler = new DownloadCertificateQueryHandler(db, user, access);

        if (scenario == "cancel")
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => handler.Handle(new(certificate.Id), ct));
        else
        {
            var result = await handler.Handle(new(certificate.Id), ct);
            if (scenario == "success") result.Value.Should().BeSameAs(stream);
            else result.Errors.Should().Equal(Error.Failure("Certificates.FileUnavailable", "Certificate download is unavailable."));
            await access.Received(1).OpenReadAsync("certificates", fileId, ct);
        }
        save.Calls.Should().Be(0);
        db.ChangeTracker.Entries().Should().BeEmpty();
        db.OutboxMessages.Local.Should().BeEmpty();
        certificate.Status.Should().Be(CertificateStatus.Ready);
        certificate.FileId.Should().Be(fileId);
        certificate.UpdatedAt.Should().Be(Now);
    }

    private static Certificate NewCertificate() => Certificate.Request(Guid.NewGuid(), "Ada", "Achievement", "owner@example.com").Value;
    private static FileReadyEvent Ready(Certificate certificate) => new(Guid.NewGuid(), "certificates", "certificate",
        certificate.Id.ToString(), $"certificate:{certificate.Id}", "application/pdf", 42);
    private static IConfiguration Configuration(string baseUrl) => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { ["AppSettings:BaseUrl"] = baseUrl }).Build();
    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(Now);
    }
}
