using Microsoft.EntityFrameworkCore;
using ModularMonolith.Shared.Infrastructure.Saga.Configurations;

namespace ModularMonolith.Shared.Infrastructure.Saga;

/// <summary>
/// Dedicated DbContext for the saga schema. Owns saga_instances and saga_outbox_messages.
/// Does NOT implement IOutboxContext — saga outbox is dispatched exclusively by ProcessSagaOutboxJob.
/// Schema: "saga". Migrations: Shared/Infrastructure/Saga/Migrations/.
/// </summary>
public sealed class SagaModuleDbContext(DbContextOptions<SagaModuleDbContext> options)
    : DbContext(options)
{
    public DbSet<SagaInstance> SagaInstances => Set<SagaInstance>();
    public DbSet<SagaOutboxMessage> SagaOutboxMessages => Set<SagaOutboxMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema("saga");
        modelBuilder.ApplyConfiguration(new SagaInstanceConfiguration());
        modelBuilder.ApplyConfiguration(new SagaOutboxMessageConfiguration());
    }
}
