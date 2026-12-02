using Hangfire;
using Microsoft.EntityFrameworkCore;
using ModularMonolith.Modules.Files.Domain;
using ModularMonolith.Modules.Files.Domain.Enums;
using ModularMonolith.Modules.Files.Infrastructure.Persistence;
using ModularMonolith.Modules.Files.Jobs;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Contracts.Events;
using ModularMonolith.Shared.Infrastructure.Inbox;
using Npgsql;

namespace ModularMonolith.Modules.Files.EventHandlers;

#pragma warning disable CA1711 // IEventHandler intentionally ends in EventHandler.
[InboxHandlerKey("files.generation-requested.handler")]
public sealed class FileGenerationRequestedEventHandler(
    FilesModuleDbContext dbContext,
    IBackgroundJobClient backgroundJobs) : IEventHandler<FileGenerationRequestedEvent>
#pragma warning restore CA1711
{
    public async Task HandleAsync(FileGenerationRequestedEvent domainEvent, CancellationToken ct)
    {
        var file = await FindAsync(domainEvent, ct);
        if (file is null)
        {
            // Store the requested key before resolution; version is recorded only on successful generation.
            var requested = FileRecord.Request(domainEvent.OwnerModule, domainEvent.OwnerType, domainEvent.OwnerId,
                domainEvent.IdempotencyKey, domainEvent.TemplateKey);
            if (requested.IsError)
                throw new ArgumentException("Invalid file generation references.", nameof(domainEvent));
            file = requested.Value;
            dbContext.FileRecords.Add(file);
            try { await dbContext.SaveChangesAsync(ct); }
            catch (DbUpdateException error) when (error.InnerException is PostgresException
                   { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "ux_file_records_owner_module_idempotency_key" })
            {
                // A concurrent delivery won the insert. Do not leave the losing Added entity tracked.
                dbContext.Entry(file).State = EntityState.Detached;
                file = await FindAsync(domainEvent, ct)
                    ?? throw new InvalidOperationException("Concurrent file request could not be reloaded.");
            }
        }

        // A crash before the Inbox mark can enqueue twice. The job's persisted claim is authoritative.
        if (file.Status is FileStatus.Pending or FileStatus.Failed)
            backgroundJobs.Enqueue<GenerateFileJob>(job => job.ExecuteAsync(file.Id.Value, null));
    }

    private Task<FileRecord?> FindAsync(FileGenerationRequestedEvent request, CancellationToken ct) =>
        dbContext.FileRecords.SingleOrDefaultAsync(file =>
            file.OwnerModule == request.OwnerModule && file.IdempotencyKey == request.IdempotencyKey, ct);
}
