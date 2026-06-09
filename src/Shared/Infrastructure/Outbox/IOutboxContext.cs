using Microsoft.EntityFrameworkCore;

namespace ModularMonolith.Shared.Infrastructure.Outbox;

/// <summary>
/// THE seam for Outbox participation. Any DbContext that wants to participate in the transactional
/// Outbox MUST implement this interface — regardless of its base class.
///
/// Both ProcessOutboxMessagesJob and CleanupOutboxMessagesJob resolve contexts exclusively via
/// IServiceProvider.GetServices&lt;IOutboxContext&gt;() — never via the concrete type.
///
/// See CLAUDE.md Section 1 for the full IOutboxContext pattern documentation.
/// </summary>
public interface IOutboxContext
{
    DbSet<OutboxMessage> OutboxMessages { get; }
    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}
