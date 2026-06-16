using Microsoft.EntityFrameworkCore;
using ModularMonolith.Shared.Infrastructure.Outbox;

namespace ModularMonolith.Modules.Notifications.Infrastructure.Persistence;

/// <summary>
/// Notifications module DbContext.
/// Extends BaseModuleDbContext to gain IOutboxContext (OutboxMessages DbSet) so that
/// NotifyItemUnderReviewEventHandler can emit ItemPublicationEmailSentEvent to the
/// notifications module outbox — picked up by ProcessOutboxMessagesJob.
///
/// Schema: "notifications". No domain entities — purely outbox-capable.
/// </summary>
public sealed class NotificationsModuleDbContext(
    DbContextOptions<NotificationsModuleDbContext> options) : BaseModuleDbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.HasDefaultSchema("notifications");
    }
}
