using System.Text.Json;
using ModularMonolith.Modules.Files.Domain;
using ModularMonolith.Modules.Files.Domain.Enums;

namespace ModularMonolith.UnitTests.Files;

public sealed class FileRecordTests
{
    private static readonly DateTime Now = new(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);
    private static readonly string Hash = new('a', 64);
    private static readonly TimeSpan Lease = TimeSpan.FromMinutes(5);

    [Fact]
    public void Request_CreatesPendingWithOwnerAndOptionalTemplate()
    {
        var file = FileRecord.Request("billing", "invoice", "external-42", "request-1", "invoice-pdf", "v1").Value;
        file.Id.Value.Should().NotBeEmpty();
        file.OwnerModule.Should().Be("billing");
        file.OwnerType.Should().Be("invoice");
        file.OwnerId.Should().Be("external-42");
        file.IdempotencyKey.Should().Be("request-1");
        file.TemplateKey.Should().Be("invoice-pdf");
        file.TemplateVersion.Should().Be("v1");
        file.Status.Should().Be(FileStatus.Pending);
        file.StorageProvider.Should().BeNull();
        file.StorageKey.Should().BeNull();
        file.ContentType.Should().BeNull();
        file.Size.Should().Be(0);
        file.Sha256.Should().BeNull();
        file.SafeError.Should().BeNull();
    }

    [Fact]
    public void Request_WithoutTemplate_IsSupported()
    {
        var file = Request();
        file.TemplateKey.Should().BeNull();
        file.TemplateVersion.Should().BeNull();
    }

    [Theory]
    [InlineData(0, "")]
    [InlineData(1, " ")]
    [InlineData(2, null)]
    [InlineData(3, "")]
    [InlineData(0, null)]
    [InlineData(1, null)]
    [InlineData(3, null)]
    public void Request_RejectsMissingRequiredFields(int field, string? invalid)
    {
        string?[] values = ["billing", "invoice", "42", "key"];
        values[field] = invalid;
        FileRecord.Request(values[0]!, values[1]!, values[2]!, values[3]!).IsError.Should().BeTrue();
    }

    [Theory]
    [InlineData(0, 100)]
    [InlineData(1, 100)]
    [InlineData(2, 128)]
    [InlineData(3, 200)]
    public void Request_EnforcesRequiredFieldLengthBoundaries(int field, int max)
    {
        string[] values = ["billing", "invoice", "42", "key"];
        values[field] = new string('x', max);
        FileRecord.Request(values[0], values[1], values[2], values[3]).IsError.Should().BeFalse();
        values[field] += "x";
        FileRecord.Request(values[0], values[1], values[2], values[3]).IsError.Should().BeTrue();
    }

    [Theory]
    [InlineData(null, "v1")]
    [InlineData("invoice", null)]
    [InlineData("", "v1")]
    [InlineData("invoice", " ")]
    public void Request_RejectsIncompleteTemplateIdentity(string? key, string? version)
    {
        FileRecord.Request("billing", "invoice", "42", "key", key, version).IsError.Should().BeTrue();
    }

    [Fact]
    public void Request_EnforcesTemplateLengthBoundaries()
    {
        FileRecord.Request("billing", "invoice", "42", "key", new string('k', 200), new string('v', 100))
            .IsError.Should().BeFalse();
        FileRecord.Request("billing", "invoice", "42", "key", new string('k', 201), "v1")
            .IsError.Should().BeTrue();
        FileRecord.Request("billing", "invoice", "42", "key", "invoice", new string('v', 101))
            .IsError.Should().BeTrue();
    }

    [Theory]
    [InlineData(FileStatus.Pending)]
    [InlineData(FileStatus.Failed)]
    public void StartProcessing_FromPendingOrFailed_ClearsErrorAndUsesPassedTime(FileStatus status)
    {
        var file = InStatus(status);
        file.StartProcessing(Now.AddMinutes(1), Lease).IsError.Should().BeFalse();
        file.Status.Should().Be(FileStatus.Processing);
        file.SafeError.Should().BeNull();
        file.UpdatedAt.Should().Be(Now.AddMinutes(1));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(long.MaxValue)]
    public void MarkReady_FromProcessing_SetsMetadataAndUsesPassedTime(long size)
    {
        var file = InStatus(FileStatus.Failed);
        file.StartProcessing(Now, Lease).IsError.Should().BeFalse();
        file.MarkReady("Local", "files/42", "application/pdf", size, Hash, Now.AddMinutes(1)).IsError.Should().BeFalse();
        file.Status.Should().Be(FileStatus.Ready);
        file.StorageProvider.Should().Be("Local");
        file.StorageKey.Should().Be("files/42");
        file.ContentType.Should().Be("application/pdf");
        file.Size.Should().Be(size);
        file.Sha256.Should().Be(Hash);
        file.SafeError.Should().BeNull();
        file.UpdatedAt.Should().Be(Now.AddMinutes(1));
    }

    [Theory]
    [InlineData(FileStatus.Pending, "ready")]
    [InlineData(FileStatus.Pending, "fail")]
    [InlineData(FileStatus.Failed, "ready")]
    [InlineData(FileStatus.Failed, "fail")]
    [InlineData(FileStatus.Ready, "start")]
    [InlineData(FileStatus.Ready, "ready")]
    [InlineData(FileStatus.Ready, "fail")]
    public void InvalidTransition_RejectsWithoutChangingAnyPublicState(FileStatus status, string transition)
    {
        var file = InStatus(status);
        var before = JsonSerializer.Serialize(file);
        var result = transition switch
        {
            "start" => file.StartProcessing(Now.AddDays(1), Lease),
            "ready" => file.MarkReady("Local", "files/changed", "text/plain", 10, Hash, Now.AddDays(1)),
            _ => file.MarkFailed(FileRecord.GenerationFailed, Now.AddDays(1))
        };
        result.IsError.Should().BeTrue();
        result.FirstError.Code.Should().Be("Files.InvalidTransition");
        JsonSerializer.Serialize(file).Should().Be(before);
    }

    [Theory]
    [InlineData(FileRecord.GenerationFailed)]
    [InlineData(FileRecord.StorageFailed)]
    [InlineData(FileRecord.TemplateFailed)]
    [InlineData(FileRecord.TemplateNotFound)]
    [InlineData(FileRecord.ModelUnavailable)]
    [InlineData(FileRecord.RenderRejected)]
    [InlineData(FileRecord.PdfServiceUnavailable)]
    [InlineData(FileRecord.GenerationTimedOut)]
    public void MarkFailed_FromProcessing_StoresOnlySafeMessageAndPassedTime(string message)
    {
        var file = InStatus(FileStatus.Processing);
        file.MarkFailed(message, Now.AddMinutes(2)).IsError.Should().BeFalse();
        file.Status.Should().Be(FileStatus.Failed);
        file.SafeError.Should().Be(message);
        file.UpdatedAt.Should().Be(Now.AddMinutes(2));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("System.Exception: failure\n at /private/example.cs:42")]
    [InlineData("Failed for person@example.test")]
    public void MarkFailed_RejectsUnsafeMessagesWithoutMutation(string? message)
    {
        AssertInvalidFailure(message!);
    }

    [Theory]
    [InlineData(500)]
    [InlineData(501)]
    public void MarkFailed_RejectsOversizedOrUnapprovedMessages(int length)
    {
        AssertInvalidFailure(new string('x', length));
    }

    [Theory]
    [InlineData("", "key", "application/pdf", 1, "valid")]
    [InlineData("Local", "", "application/pdf", 1, "valid")]
    [InlineData("Local", "key", " ", 1, "valid")]
    [InlineData("Local", "key", "application/pdf", -1, "valid")]
    [InlineData("Local", "key", "application/pdf", 1, "short")]
    [InlineData("Local", "key", "application/pdf", 1, "nonhex")]
    [InlineData("Local", "key", "application/pdf", 1, "long")]
    public void MarkReady_RejectsInvalidMetadataWithoutMutation(string provider, string key, string contentType, long size, string hash)
    {
        AssertInvalidReady(provider, key, contentType, size, hash switch
        {
            "valid" => Hash,
            "nonhex" => new string('g', 64),
            "long" => new string('a', 65),
            _ => hash
        });
    }

    [Fact]
    public void MarkReady_EnforcesMetadataLengthBoundaries()
    {
        var file = InStatus(FileStatus.Processing);
        file.MarkReady(new string('p', 100), new string('k', 1024), new string('t', 200), 0, Hash.ToUpperInvariant(), Now)
            .IsError.Should().BeFalse();
        AssertInvalidReady(new string('p', 101), "key", "application/pdf", 0, Hash);
        AssertInvalidReady("Local", new string('k', 1025), "application/pdf", 0, Hash);
        AssertInvalidReady("Local", "key", new string('t', 201), 0, Hash);
    }

    [Theory]
    [InlineData(-1, false)]
    [InlineData(0, true)]
    [InlineData(1, true)]
    public void StartProcessing_ProcessingLeaseBoundary_RejectsFreshAndReclaimsAbandoned(long ticksFromExpiry, bool allowed)
    {
        var file = InStatus(FileStatus.Processing);
        var before = JsonSerializer.Serialize(file);
        var claimTime = Now.Add(Lease).AddTicks(ticksFromExpiry);
        var result = file.StartProcessing(claimTime, Lease);
        result.IsError.Should().Be(!allowed);
        if (allowed)
        {
            file.Status.Should().Be(FileStatus.Processing);
            file.UpdatedAt.Should().Be(claimTime);
            file.SafeError.Should().BeNull();
            file.StartProcessing(claimTime.AddTicks(1), Lease).FirstError.Code.Should().Be("Files.InvalidTransition");
        }
        else
        {
            result.FirstError.Code.Should().Be("Files.InvalidTransition");
            result.FirstError.Description.Should().Be("The file cannot perform this transition in its current state.");
            JsonSerializer.Serialize(file).Should().Be(before);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void StartProcessing_RejectsNonPositiveLeaseWithoutMutation(int seconds)
    {
        var file = Request();
        var before = JsonSerializer.Serialize(file);
        var result = file.StartProcessing(Now, TimeSpan.FromSeconds(seconds));
        result.FirstError.Code.Should().Be("Files.InvalidLease");
        result.FirstError.Description.Should().Be("A positive processing lease is required.");
        JsonSerializer.Serialize(file).Should().Be(before);
    }

    [Fact]
    public void Regenerate_FromReady_ClearsAllStorageMetadataAndPreservesOwnerAndTemplate()
    {
        var file = FileRecord.Request("billing", "invoice", "42", "key", "invoice", "v1").Value;
        file.StartProcessing(Now, Lease).IsError.Should().BeFalse();
        file.MarkReady("Local", "old/object", "application/pdf", 123, Hash, Now).IsError.Should().BeFalse();
        var id = file.Id;
        var createdAt = file.CreatedAt;
        var result = file.Regenerate(Now.AddMinutes(1));
        result.IsError.Should().BeFalse();
        file.Status.Should().Be(FileStatus.Processing);
        file.StorageProvider.Should().BeNull();
        file.StorageKey.Should().BeNull();
        file.ContentType.Should().BeNull();
        file.Size.Should().Be(0);
        file.Sha256.Should().BeNull();
        file.SafeError.Should().BeNull();
        file.UpdatedAt.Should().Be(Now.AddMinutes(1));
        file.Id.Should().Be(id);
        file.CreatedAt.Should().Be(createdAt);
        file.OwnerModule.Should().Be("billing");
        file.OwnerType.Should().Be("invoice");
        file.OwnerId.Should().Be("42");
        file.IdempotencyKey.Should().Be("key");
        file.TemplateKey.Should().Be("invoice");
        file.TemplateVersion.Should().Be("v1");
    }

    [Theory]
    [InlineData(FileStatus.Pending)]
    [InlineData(FileStatus.Processing)]
    [InlineData(FileStatus.Failed)]
    public void Regenerate_FromNonReady_RejectsWithoutMutation(FileStatus status)
    {
        var file = InStatus(status);
        var before = JsonSerializer.Serialize(file);
        var result = file.Regenerate(Now.AddDays(1));
        result.FirstError.Code.Should().Be("Files.InvalidTransition");
        JsonSerializer.Serialize(file).Should().Be(before);
    }

    [Theory]
    [InlineData(FileFailureCategory.GenerationFailed, "File generation failed.")]
    [InlineData(FileFailureCategory.StorageFailed, "File storage failed.")]
    [InlineData(FileFailureCategory.TemplateFailed, "File template failed.")]
    [InlineData(FileFailureCategory.TemplateNotFound, "File template not found.")]
    [InlineData(FileFailureCategory.ModelUnavailable, "File model unavailable.")]
    [InlineData(FileFailureCategory.RenderRejected, "File render rejected.")]
    [InlineData(FileFailureCategory.PdfServiceUnavailable, "PDF service unavailable.")]
    [InlineData(FileFailureCategory.GenerationTimedOut, "File generation timed out.")]
    [InlineData((FileFailureCategory)999, "File generation failed.")]
    public void SafeErrorFor_MapsCategoriesToApprovedStablePublicMessages(FileFailureCategory category, string expected)
    {
        var message = FileRecord.SafeErrorFor(category);
        message.Should().Be(expected);
        var file = InStatus(FileStatus.Processing);
        file.MarkFailed(message, Now).IsError.Should().BeFalse();
        file.SafeError.Should().Be(expected);
    }

    private static void AssertInvalidReady(string provider, string key, string contentType, long size, string hash)
    {
        var file = InStatus(FileStatus.Processing);
        var before = JsonSerializer.Serialize(file);
        file.MarkReady(provider, key, contentType, size, hash, Now.AddDays(1)).IsError.Should().BeTrue();
        JsonSerializer.Serialize(file).Should().Be(before);
    }

    private static void AssertInvalidFailure(string message)
    {
        var file = InStatus(FileStatus.Processing);
        var before = JsonSerializer.Serialize(file);
        file.MarkFailed(message, Now.AddDays(1)).IsError.Should().BeTrue();
        JsonSerializer.Serialize(file).Should().Be(before);
    }

    private static FileRecord Request() => FileRecord.Request("billing", "invoice", "42", "key").Value;

    private static FileRecord InStatus(FileStatus status)
    {
        var file = Request();
        if (status == FileStatus.Pending) return file;
        file.StartProcessing(Now, Lease).IsError.Should().BeFalse();
        if (status == FileStatus.Ready)
            file.MarkReady("Local", "files/42", "application/pdf", 1, Hash, Now).IsError.Should().BeFalse();
        if (status == FileStatus.Failed)
            file.MarkFailed(FileRecord.GenerationFailed, Now).IsError.Should().BeFalse();
        return file;
    }
}
