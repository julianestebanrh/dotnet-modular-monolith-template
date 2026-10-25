using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using ModularMonolith.IntegrationTests.Infrastructure;
using ModularMonolith.Modules.Files.Domain;
using ModularMonolith.Modules.Files.Domain.Enums;
using ModularMonolith.Modules.Files.Infrastructure.Persistence;
using Npgsql;

namespace ModularMonolith.IntegrationTests.Files;

[Collection("Integration")]
public sealed class FilePersistenceTests(IntegrationTestFixture fixture)
{
    [Fact]
    public async Task Startup_AppliesFilesMigrationWithoutFixtureMigratingFiles()
    {
        using var scope = fixture.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FilesModuleDbContext>();
        var applied = await db.Database.GetAppliedMigrationsAsync();
        applied.Intersect(db.Database.GetMigrations()).Should().Contain(m => m.EndsWith("_Initial", StringComparison.Ordinal));
        (await db.Database.GetPendingMigrationsAsync()).Should().BeEmpty();
        (await db.FileRecords.AsNoTracking().CountAsync()).Should().BeGreaterThanOrEqualTo(0);
    }

    [Fact]
    public void Xmin_IsSystemRowVersion_WithSynchronizedSnapshotAndNoSchemaSql()
    {
        using var scope = fixture.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FilesModuleDbContext>();
        var property = db.Model.FindEntityType(typeof(FileRecord))!.FindProperty("xmin")!;
        property.IsShadowProperty().Should().BeTrue();
        property.ClrType.Should().Be<uint>();
        property.IsConcurrencyToken.Should().BeTrue();
        property.ValueGenerated.Should().Be(ValueGenerated.OnAddOrUpdate);
        property.GetColumnName().Should().Be("xmin");
        property.GetColumnType().Should().Be("xid");
        db.Database.HasPendingModelChanges().Should().BeFalse();

        // Compare the latest shipped migration to the current model. Npgsql suppresses system-column DDL:
        // xmin lives in the snapshot, but no physical column should ever be added for it.
        var migrations = db.GetService<IMigrationsAssembly>();
        var latest = migrations.Migrations.OrderBy(m => m.Key, StringComparer.Ordinal).Last();
        var migration = migrations.CreateMigration(latest.Value, db.Database.ProviderName!);
        var previous = db.GetService<IModelRuntimeInitializer>().Initialize(migration.TargetModel, designTime: true);
        var current = db.GetService<IDesignTimeModel>().Model;
        var operations = db.GetService<IMigrationsModelDiffer>().GetDifferences(previous.GetRelationalModel(), current.GetRelationalModel());
        var sql = db.GetService<IMigrationsSqlGenerator>().Generate(operations, current);
        sql.Should().BeEmpty("xmin already exists; no schema SQL, destructive or otherwise, is needed");
    }

    [Fact]
    public async Task ConcurrentClaims_SecondSaveIsRejected_AndFirstClaimWins()
    {
        var file = FileRecord.Request("billing", "invoice", Guid.NewGuid().ToString(), Guid.NewGuid().ToString()).Value;
        using (var scope = fixture.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FilesModuleDbContext>();
            db.FileRecords.Add(file);
            await db.SaveChangesAsync();
        }

        using var firstScope = fixture.CreateScope();
        using var secondScope = fixture.CreateScope();
        var firstDb = firstScope.ServiceProvider.GetRequiredService<FilesModuleDbContext>();
        var secondDb = secondScope.ServiceProvider.GetRequiredService<FilesModuleDbContext>();
        var first = await firstDb.FileRecords.SingleAsync(f => f.Id == file.Id);
        var second = await secondDb.FileRecords.SingleAsync(f => f.Id == file.Id);
        var now = TimeProvider.System.GetUtcNow().UtcDateTime;
        first.StartProcessing(now, TimeSpan.FromMinutes(5)).IsError.Should().BeFalse();
        second.StartProcessing(now.AddSeconds(1), TimeSpan.FromMinutes(5)).IsError.Should().BeFalse();
        await firstDb.SaveChangesAsync();
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => secondDb.SaveChangesAsync());

        using var readScope = fixture.CreateScope();
        var readDb = readScope.ServiceProvider.GetRequiredService<FilesModuleDbContext>();
        var stored = await readDb.FileRecords.AsNoTracking().SingleAsync(f => f.Id == file.Id);
        // Postgres keeps microseconds while DateTime keeps 100 ns ticks on Linux.
        stored.Should().BeEquivalentTo(first, options => options
            .Using<DateTime>(context => context.Subject.Should().BeCloseTo(context.Expectation, TimeSpan.FromMilliseconds(1)))
            .WhenTypeIs<DateTime>());
        stored.Status.Should().Be(FileStatus.Processing);
        stored.SafeError.Should().BeNull();
        (await readDb.FileRecords.CountAsync(f => f.IdempotencyKey == file.IdempotencyKey)).Should().Be(1);
    }

    [Fact]
    public async Task FileRecord_RoundTripsReadyMetadataAndAuditTimestamps_WithStringStatus()
    {
        var file = FileRecord.Request("billing", "invoice", Guid.NewGuid().ToString(), Guid.NewGuid().ToString(), "invoice", "v1").Value;
        var now = TimeProvider.System.GetUtcNow().UtcDateTime;
        file.StartProcessing(now, TimeSpan.FromMinutes(5)).IsError.Should().BeFalse();
        file.MarkReady("Local", $"files/{file.Id.Value:N}", "application/pdf", 123, new string('a', 64), now).IsError.Should().BeFalse();

        using (var scope = fixture.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FilesModuleDbContext>();
            db.FileRecords.Add(file);
            await db.SaveChangesAsync();
        }

        using var readScope = fixture.CreateScope();
        var readDb = readScope.ServiceProvider.GetRequiredService<FilesModuleDbContext>();
        var stored = await readDb.FileRecords.AsNoTracking().SingleAsync(f => f.Id == file.Id);
        stored.Should().BeEquivalentTo(file, options => options.Excluding(f => f.CreatedAt).Excluding(f => f.UpdatedAt));
        stored.CreatedAt.Should().BeCloseTo(now, TimeSpan.FromSeconds(10));
        stored.UpdatedAt.Should().BeOnOrAfter(stored.CreatedAt);
        var status = await readDb.Database.SqlQuery<string>($"SELECT status AS \"Value\" FROM files.file_records WHERE id = {file.Id.Value}").SingleAsync();
        status.Should().Be("Ready");
    }

    [Fact]
    public async Task FileRecord_RoundTripsPendingAndFailedNullableMetadata()
    {
        var pending = FileRecord.Request("billing", "invoice", Guid.NewGuid().ToString(), Guid.NewGuid().ToString()).Value;
        var failed = FileRecord.Request("billing", "invoice", Guid.NewGuid().ToString(), Guid.NewGuid().ToString()).Value;
        var now = TimeProvider.System.GetUtcNow().UtcDateTime;
        failed.StartProcessing(now, TimeSpan.FromMinutes(5)).IsError.Should().BeFalse();
        failed.MarkFailed(FileRecord.StorageFailed, now).IsError.Should().BeFalse();
        using (var scope = fixture.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FilesModuleDbContext>();
            db.FileRecords.AddRange(pending, failed);
            await db.SaveChangesAsync();
        }
        using var readScope = fixture.CreateScope();
        var readDb = readScope.ServiceProvider.GetRequiredService<FilesModuleDbContext>();
        var storedPending = await readDb.FileRecords.AsNoTracking().SingleAsync(f => f.Id == pending.Id);
        storedPending.Status.Should().Be(FileStatus.Pending);
        storedPending.StorageKey.Should().BeNull();
        storedPending.TemplateKey.Should().BeNull();
        storedPending.TemplateVersion.Should().BeNull();
        var storedFailed = await readDb.FileRecords.AsNoTracking().SingleAsync(f => f.Id == failed.Id);
        storedFailed.Status.Should().Be(FileStatus.Failed);
        storedFailed.SafeError.Should().Be(FileRecord.StorageFailed);
    }

    [Fact]
    public async Task Idempotency_IsUniqueWithinOwnerModule_AndDuplicateLeavesStoredRecordUnchanged()
    {
        var key = Guid.NewGuid().ToString();
        var owner = Guid.NewGuid().ToString();
        var first = FileRecord.Request(owner, "invoice", "42", key).Value;
        var otherOwner = FileRecord.Request($"other-{owner}", "invoice", "43", key).Value;
        using (var scope = fixture.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FilesModuleDbContext>();
            db.FileRecords.AddRange(first, otherOwner);
            await db.SaveChangesAsync();
        }
        using (var scope = fixture.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FilesModuleDbContext>();
            db.FileRecords.Add(FileRecord.Request(owner, "different-type", "different-id", key).Value);
            var failure = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
            var postgres = failure.InnerException.Should().BeOfType<PostgresException>().Subject;
            postgres.SqlState.Should().Be(PostgresErrorCodes.UniqueViolation);
            postgres.ConstraintName.Should().Be("ux_file_records_owner_module_idempotency_key");
        }
        using var readScope = fixture.CreateScope();
        var readDb = readScope.ServiceProvider.GetRequiredService<FilesModuleDbContext>();
        var stored = await readDb.FileRecords.AsNoTracking().Where(f => f.IdempotencyKey == key).ToListAsync();
        stored.Should().HaveCount(2);
        stored.Single(f => f.OwnerModule == owner).Should().BeEquivalentTo(first,
            options => options.Excluding(f => f.CreatedAt).Excluding(f => f.UpdatedAt));
        stored.Single(f => f.OwnerModule != owner).Id.Should().Be(otherOwner.Id);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public void Startup_WithoutStorageProvider_FailsWithClearNonSecretMessage(string? provider)
    {
        using var factory = fixture.Factory.WithWebHostBuilder(builder =>
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(
                new Dictionary<string, string?> { ["Storage:Provider"] = provider })));
        Action start = () => factory.CreateClient();
        var exception = Record.Exception(start);
        exception.Should().NotBeNull();
        var errors = exception is AggregateException aggregate
            ? aggregate.Flatten().InnerExceptions.AsEnumerable()
            : [exception];
        errors.OfType<OptionsValidationException>().SelectMany(error => error.Failures)
            .Should().Contain("Files module requires Storage:Provider to be configured.");
    }
}
