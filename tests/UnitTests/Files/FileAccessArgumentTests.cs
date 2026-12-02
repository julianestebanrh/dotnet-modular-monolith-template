using ErrorOr;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ModularMonolith.Modules.Files;
using ModularMonolith.Modules.Files.Infrastructure.Persistence;
using ModularMonolith.Shared.Application.Ports;
using NSubstitute;

namespace ModularMonolith.UnitTests.Files;

public sealed class FileAccessArgumentTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("oversized")]
    public async Task InvalidOwner_IsNotFoundAcrossEveryRead_WithoutStorageAccess(string? owner)
    {
        if (owner == "oversized") owner = new string('x', 101);
        var storage = Substitute.For<IFileStorage>();
        using var provider = CreateProvider(storage);
        using var scope = provider.CreateScope();
        var access = scope.ServiceProvider.GetRequiredService<IFileAccess>();
        var id = Guid.NewGuid();
        var metadata = await access.GetMetadataAsync(owner!, id);
        var lookup = await access.FindByIdempotencyKeyAsync(owner!, "key");
        var stream = await access.OpenReadAsync(owner!, id);
        var url = await access.GetTemporaryUrlAsync(owner!, id, TimeSpan.FromMinutes(1));
        foreach (var error in new[] { metadata.FirstError, lookup.FirstError, stream.FirstError, url.FirstError })
            error.Should().Be(Error.NotFound("files.not_found", "File not found."));
        storage.ReceivedCalls().Should().BeEmpty();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("oversized")]
    public async Task InvalidIdempotencyKey_IsValidation_WithoutStorageAccess(string? key)
    {
        if (key == "oversized") key = new string('k', 201);
        var storage = Substitute.For<IFileStorage>();
        using var provider = CreateProvider(storage);
        using var scope = provider.CreateScope();
        var result = await scope.ServiceProvider.GetRequiredService<IFileAccess>()
            .FindByIdempotencyKeyAsync("billing", key!);
        result.FirstError.Should().Be(Error.Validation("files.invalid_idempotency_key",
            "An idempotency key of at most 200 characters is required."));
        storage.ReceivedCalls().Should().BeEmpty();
    }

    [Fact]
    public async Task EmptyId_IsNotFoundAcrossIdReads_WithoutStorageAccess()
    {
        var storage = Substitute.For<IFileStorage>();
        using var provider = CreateProvider(storage);
        using var scope = provider.CreateScope();
        var access = scope.ServiceProvider.GetRequiredService<IFileAccess>();
        var metadata = await access.GetMetadataAsync("billing", Guid.Empty);
        var stream = await access.OpenReadAsync("billing", Guid.Empty);
        var url = await access.GetTemporaryUrlAsync("billing", Guid.Empty, TimeSpan.FromMinutes(1));
        metadata.FirstError.Should().Be(Error.NotFound("files.not_found", "File not found."));
        stream.FirstError.Should().Be(metadata.FirstError);
        url.FirstError.Should().Be(metadata.FirstError);
        storage.ReceivedCalls().Should().BeEmpty();
    }

    private static ServiceProvider CreateProvider(IFileStorage storage)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Storage:Provider"] = "Local"
        }).Build();
        // Invalid arguments must be rejected before any database connection is attempted.
        var db = new FilesModuleDbContext(new DbContextOptionsBuilder<FilesModuleDbContext>().Options);
        return new ServiceCollection().AddLogging().AddSingleton<IConfiguration>(config)
            .AddFilesModule(config).AddSingleton(db).AddSingleton(storage).BuildServiceProvider();
    }
}
