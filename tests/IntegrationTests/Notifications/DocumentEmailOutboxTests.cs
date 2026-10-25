using ErrorOr;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using ModularMonolith.IntegrationTests.Infrastructure;
using ModularMonolith.Modules.Identity.Infrastructure.Persistence;
using ModularMonolith.Modules.Notifications.Application;
using ModularMonolith.Shared.Application.Ports;
using ModularMonolith.Shared.Contracts.Events;
using ModularMonolith.Shared.Infrastructure.Outbox;

namespace ModularMonolith.IntegrationTests.Notifications;

[Collection("Integration")]
public sealed class DocumentEmailOutboxTests(IntegrationTestFixture fixture)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OwnerOutbox_DeliversOneDocumentEmail_WithAttachmentOrOversizedLinkFallback(bool oversized)
    {
        const string owner = "Identity";
        const string originalName = "../documents\\report\r\n.pdf";
        const long attachmentMaxBytes = 64;
        var bytes = "%PDF-1.7\nsmall document\n%%EOF"u8.ToArray();
        var fileId = Guid.NewGuid();
        var email = $"document-{Guid.NewGuid():N}@test.com";
        var downloadUrl = $"https://owner.example.test/documents/{fileId}";
        var fileAccess = new DocumentFileAccess(owner, fileId, bytes,
            oversized ? attachmentMaxBytes + 1 : bytes.Length);
        var sender = new FakeEmailSender();
        using var factory = fixture.Factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, configuration) =>
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["SmtpSettings:AttachmentMaxBytes"] = "64"
                }));
            builder.ConfigureTestServices(services =>
            {
                // Drive the real job explicitly while polling; do not race a recurring worker.
                foreach (var service in services.Where(descriptor => descriptor.ServiceType == typeof(IHostedService) &&
                             (descriptor.ImplementationType?.Namespace?.StartsWith("Hangfire", StringComparison.Ordinal) == true ||
                              descriptor.ImplementationFactory?.Method.DeclaringType?.Namespace?.StartsWith("Hangfire", StringComparison.Ordinal) == true)).ToArray())
                    services.Remove(service);
                services.RemoveAll<IEmailSender>();
                services.AddSingleton<IEmailSender>(sender);
                services.RemoveAll<IFileAccess>();
                services.AddSingleton<IFileAccess>(fileAccess);
            });
        });

        var request = new DocumentEmailRequestedEvent(owner, email, "Document recipient", "Your document",
            "Your document is ready.", [new EmailFileReference(fileId, originalName)], downloadUrl);
        Guid messageId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IdentityModuleDbContext>();
            var utcNow = scope.ServiceProvider.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime;
            var message = OutboxMessage.Create(request, utcNow);
            messageId = message.Id;
            db.OutboxMessages.Add(message);
            await db.SaveChangesAsync();
        }

        var job = factory.Services.GetRequiredService<ProcessOutboxMessagesJob>();
        await PollHelper.WaitUntilAsync(async () =>
        {
            await job.Execute();
            using var scope = factory.Services.CreateScope();
            return sender.Messages.Any(message => message.To == email) &&
                await scope.ServiceProvider.GetRequiredService<IdentityModuleDbContext>().OutboxMessages
                    .AnyAsync(message => message.Id == messageId && message.ProcessedOnUtc != null &&
                        message.RetryCount == 0 && message.Error == null);
        }, timeout: TimeSpan.FromSeconds(30));

        // A later Outbox pass must not deliver an already processed message again.
        await job.Execute();
        var delivered = sender.Messages.Should().ContainSingle(message => message.To == email).Subject;
        delivered.Subject.Should().Be(request.Subject);
        delivered.TextBody.Should().Contain(request.Message).And.Contain(downloadUrl);
        delivered.HtmlBody.Should().Contain(request.Message).And.Contain(downloadUrl);
        fileAccess.MetadataReads.Should().Be(1);
        if (oversized)
        {
            delivered.Attachments.Should().BeNullOrEmpty();
            fileAccess.StreamReads.Should().Be(0, "oversized metadata must avoid reading the file");
        }
        else
        {
            var attachment = delivered.Attachments.Should().ContainSingle().Subject;
            attachment.Content.Should().Equal(bytes);
            attachment.ContentType.Should().Be("application/pdf");
            // Sanitization belongs to MIME construction, after this fake-sender boundary.
            attachment.FileName.Should().Be(originalName);
            fileAccess.StreamReads.Should().Be(1);
        }

        // Preserve the existing fake's body-only view and Clear behavior for other tests.
        sender.SentEmails.Should().ContainSingle(message => message.To == email).Which.Should()
            .Be(new SentEmail(delivered.To, delivered.Subject, delivered.TextBody, delivered.HtmlBody));
        sender.Clear();
        sender.Messages.Should().BeEmpty();
        sender.SentEmails.Should().BeEmpty();
    }

    private sealed class DocumentFileAccess(string owner, Guid fileId, byte[] bytes, long declaredSize) : IFileAccess
    {
        public int MetadataReads { get; private set; }
        public int StreamReads { get; private set; }

        public Task<ErrorOr<FileMetadata>> GetMetadataAsync(string ownerModule, Guid id, CancellationToken ct = default)
        {
            MetadataReads++;
            if (ownerModule != owner || id != fileId)
                return Task.FromResult<ErrorOr<FileMetadata>>(Error.NotFound("files.not_found", "File not found."));
            var now = TimeProvider.System.GetUtcNow().UtcDateTime;
            return Task.FromResult<ErrorOr<FileMetadata>>(new FileMetadata(fileId, "document", "owner-reference",
                "application/pdf", declaredSize, null, FileAccessStatus.Ready, "tests.document", "1", now, now));
        }

        public Task<ErrorOr<Stream>> OpenReadAsync(string ownerModule, Guid id, CancellationToken ct = default)
        {
            StreamReads++;
            if (ownerModule != owner || id != fileId)
                return Task.FromResult<ErrorOr<Stream>>(Error.NotFound("files.not_found", "File not found."));
            return Task.FromResult<ErrorOr<Stream>>(new MemoryStream(bytes, writable: false));
        }

        public Task<ErrorOr<FileMetadata>> FindByIdempotencyKeyAsync(string ownerModule, string idempotencyKey,
            CancellationToken ct = default) => throw new NotSupportedException();

        public Task<ErrorOr<Uri?>> GetTemporaryUrlAsync(string ownerModule, Guid id, TimeSpan lifetime,
            CancellationToken ct = default) => throw new NotSupportedException();
    }
}
