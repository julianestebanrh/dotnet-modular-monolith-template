using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using ModularMonolith.Modules.Identity.Domain;
using ModularMonolith.Shared.Infrastructure.Outbox;
using ModularMonolith.Shared.Infrastructure.Outbox.Configurations;

namespace ModularMonolith.Modules.Identity.Infrastructure.Persistence;

/// <summary>
/// IdentityModuleDbContext cannot inherit BaseModuleDbContext because it must inherit
/// IdentityDbContext (C# single inheritance). IOutboxContext is implemented directly.
/// See CLAUDE.md Section 1 — IOutboxContext composition over inheritance.
/// </summary>
public sealed class IdentityModuleDbContext(DbContextOptions<IdentityModuleDbContext> options)
    : IdentityDbContext<ApplicationUser, IdentityRole<Guid>, Guid>(options), IOutboxContext
{
    // IOutboxContext — explicit property so the interceptor can reach outbox rows
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();

    public DbSet<RefreshToken> RefreshTokens { get; set; } = null!;
    public DbSet<RevokedAccessToken> RevokedAccessTokens => Set<RevokedAccessToken>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        // MUST call base first — sets up all Identity tables
        base.OnModelCreating(builder);

        builder.HasDefaultSchema("identity");

        builder.ApplyConfiguration(new OutboxMessageConfiguration());
        builder.ApplyConfigurationsFromAssembly(typeof(IdentityModuleDbContext).Assembly);
    }
}
