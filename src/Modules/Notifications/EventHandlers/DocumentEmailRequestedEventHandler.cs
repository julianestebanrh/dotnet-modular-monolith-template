using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ModularMonolith.Modules.Notifications.Application;
using ModularMonolith.Modules.Notifications.Infrastructure;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Application.Ports;
using ModularMonolith.Shared.Contracts.Events;
using ModularMonolith.Shared.Infrastructure.Inbox;

namespace ModularMonolith.Modules.Notifications.EventHandlers;

#pragma warning disable CA1711 // IEventHandler intentionally ends in EventHandler
[InboxHandlerKey("notifications.document-email-requested.handler")]
public sealed partial class DocumentEmailRequestedEventHandler(
    IServiceProvider serviceProvider,
    IEmailSender emailSender,
    IEmailComposer emailComposer,
    IOptions<SmtpSettings> options,
    ILogger<DocumentEmailRequestedEventHandler> logger) : IEventHandler<DocumentEmailRequestedEvent>
#pragma warning restore CA1711
{
    [LoggerMessage(Level = LogLevel.Information, Message = "Sending document email with {AttachmentCount} attachments")]
    private static partial void LogSendingDocumentEmail(ILogger logger, int attachmentCount);

    public async Task HandleAsync(DocumentEmailRequestedEvent domainEvent, CancellationToken ct)
    {
        if (!Uri.TryCreate(domainEvent.DownloadUrl, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            throw new ArgumentException("DownloadUrl must be an absolute HTTP(S) URI.", nameof(domainEvent));

        ct.ThrowIfCancellationRequested();
        var attachments = await ReadAttachmentsAsync(domainEvent, ct);
        var message = emailComposer.Compose("document-delivery", domainEvent.ToEmail, domainEvent.Subject,
            new DocumentDeliveryModel(domainEvent.RecipientName, domainEvent.Message,
                domainEvent.Files.Select(file => file.FileName).ToArray(), domainEvent.DownloadUrl, attachments.Count > 0))
            with { Attachments = attachments };

        LogSendingDocumentEmail(logger, attachments.Count);
        await emailSender.SendAsync(message, ct);
    }

    private async Task<IReadOnlyList<EmailAttachment>> ReadAttachmentsAsync(DocumentEmailRequestedEvent request, CancellationToken ct)
    {
        if (request.Files.Count == 0)
            return [];

        try
        {
            // Files is optional in generated projects; depend only on its shared read-only port.
            var fileAccess = serviceProvider.GetService<IFileAccess>();
            if (fileAccess is null)
                return [];

            var limit = options.Value.AttachmentMaxBytes;
            var metadata = new List<FileMetadata>(request.Files.Count);
            long declaredTotal = 0;
            foreach (var reference in request.Files)
            {
                var result = await fileAccess.GetMetadataAsync(request.OwnerModule, reference.FileId, ct);
                if (result.IsError || result.Value.Status != FileAccessStatus.Ready ||
                    result.Value.Size < 0 || result.Value.Size > limit - declaredTotal)
                    return [];

                declaredTotal += result.Value.Size;
                metadata.Add(result.Value);
            }

            var attachments = new List<EmailAttachment>(request.Files.Count);
            long actualTotal = 0;
            var buffer = new byte[81920];
            for (var index = 0; index < request.Files.Count; index++)
            {
                var reference = request.Files[index];
                var result = await fileAccess.OpenReadAsync(request.OwnerModule, reference.FileId, ct);
                if (result.IsError)
                    return [];

                await using var stream = result.Value;
                using var content = new MemoryStream();
                // Metadata is only a snapshot. Bound reads independently and discard every attachment on mismatch.
                var remaining = Math.Min(metadata[index].Size, limit - actualTotal);
                while (true)
                {
                    var readLength = remaining < buffer.Length ? (int)remaining + 1 : buffer.Length;
                    var read = await stream.ReadAsync(buffer.AsMemory(0, readLength), ct);
                    if (read == 0)
                        break;
                    if (read > remaining)
                        return [];

                    content.Write(buffer, 0, read);
                    remaining -= read;
                    actualTotal += read;
                }

                // A stream that ends before its declared size is a truncated file, never a complete attachment.
                if (remaining != 0)
                    return [];

                attachments.Add(new EmailAttachment(reference.FileName, metadata[index].ContentType, content.ToArray()));
            }

            return attachments;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // File failures must not prevent link delivery or expose provider exception details in logs.
            return [];
        }
    }
}
