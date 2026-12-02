using ErrorOr;
using ModularMonolith.Modules.Certificates.Domain;
using ModularMonolith.Modules.Certificates.Domain.Enums;

namespace ModularMonolith.UnitTests.Certificates;

public sealed class CertificateTests
{
    private static readonly DateTime Now = new(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Request_CapturesOwnerAndRecipientSnapshotInRequestedState()
    {
        var userId = Guid.NewGuid();
        var result = Certificate.Request(userId, "Ada Lovelace", "Achievement", "ada@example.com");

        result.IsError.Should().BeFalse();
        var certificate = result.Value;
        certificate.Id.Should().NotBeEmpty();
        certificate.UserId.Should().Be(userId);
        certificate.RecipientName.Should().Be("Ada Lovelace");
        certificate.Title.Should().Be("Achievement");
        certificate.RequesterEmail.Should().Be("ada@example.com");
        certificate.Status.Should().Be(CertificateStatus.Requested);
        certificate.FileId.Should().BeNull();
        certificate.DomainEvents.Should().BeEmpty();
    }

    [Theory]
    [InlineData(0, null)]
    [InlineData(0, "")]
    [InlineData(0, " ")]
    [InlineData(1, null)]
    [InlineData(1, "")]
    [InlineData(1, " ")]
    [InlineData(2, null)]
    [InlineData(2, "")]
    [InlineData(2, " ")]
    public void Request_RejectsMissingSnapshotFields(int field, string? value)
    {
        string[] fields = ["Ada", "Achievement", "ada@example.com"];
        fields[field] = value!;
        var result = Certificate.Request(Guid.NewGuid(), fields[0], fields[1], fields[2]);
        result.IsError.Should().BeTrue();
        result.FirstError.Type.Should().Be(ErrorType.Validation);
        result.FirstError.Code.Should().Be("Certificates.InvalidRequest");
    }

    [Theory]
    [InlineData(0, 200)]
    [InlineData(1, 200)]
    [InlineData(2, 320)]
    public void Request_EnforcesSnapshotLengthBoundaries(int field, int maximum)
    {
        string[] fields = ["Ada", "Achievement", "ada@example.com"];
        fields[field] = new string('x', maximum);
        var accepted = Certificate.Request(Guid.NewGuid(), fields[0], fields[1], fields[2]);
        accepted.IsError.Should().BeFalse();
        new[] { accepted.Value.RecipientName, accepted.Value.Title, accepted.Value.RequesterEmail }[field]
            .Should().Be(fields[field]);

        fields[field] += "x";
        var rejected = Certificate.Request(Guid.NewGuid(), fields[0], fields[1], fields[2]);
        rejected.IsError.Should().BeTrue();
        rejected.FirstError.Code.Should().Be("Certificates.InvalidRequest");
    }

    [Fact]
    public void Request_RejectsEmptyOwner()
    {
        var result = Certificate.Request(Guid.Empty, "Ada", "Achievement", "ada@example.com");
        result.IsError.Should().BeTrue();
        result.FirstError.Code.Should().Be("Certificates.InvalidRequest");
    }

    [Fact]
    public void MarkReady_FromRequested_AssociatesFileWithoutChangingSnapshot()
    {
        var certificate = Request();
        var fileId = Guid.NewGuid();
        var snapshot = Snapshot(certificate);

        certificate.MarkReady(fileId, Now).IsError.Should().BeFalse();

        certificate.Status.Should().Be(CertificateStatus.Ready);
        certificate.FileId.Should().Be(fileId);
        Snapshot(certificate).Should().Be(snapshot);
        certificate.DomainEvents.Should().BeEmpty();
    }

    [Fact]
    public void MarkFailed_FromRequested_LeavesFileAbsentAndSnapshotUnchanged()
    {
        var certificate = Request();
        var snapshot = Snapshot(certificate);

        certificate.MarkFailed(Now).IsError.Should().BeFalse();

        certificate.Status.Should().Be(CertificateStatus.Failed);
        certificate.FileId.Should().BeNull();
        Snapshot(certificate).Should().Be(snapshot);
        certificate.DomainEvents.Should().BeEmpty();
    }

    [Fact]
    public void MarkReady_RejectsEmptyFileWithoutChangingState()
    {
        var certificate = Request();
        var snapshot = Snapshot(certificate);

        var result = certificate.MarkReady(Guid.Empty, Now);

        result.IsError.Should().BeTrue();
        result.FirstError.Code.Should().Be("Certificates.InvalidFile");
        certificate.Status.Should().Be(CertificateStatus.Requested);
        certificate.FileId.Should().BeNull();
        Snapshot(certificate).Should().Be(snapshot);
        certificate.DomainEvents.Should().BeEmpty();
    }

    [Theory]
    [InlineData(CertificateStatus.Ready, true)]
    [InlineData(CertificateStatus.Ready, false)]
    [InlineData(CertificateStatus.Failed, true)]
    [InlineData(CertificateStatus.Failed, false)]
    public void TerminalStates_RejectFurtherTransitionsWithoutChangingState(CertificateStatus status, bool markReady)
    {
        var certificate = Request();
        var fileId = Guid.NewGuid();
        if (status == CertificateStatus.Ready)
            certificate.MarkReady(fileId, Now).IsError.Should().BeFalse();
        else
            certificate.MarkFailed(Now).IsError.Should().BeFalse();
        var snapshot = Snapshot(certificate);
        var previousFileId = certificate.FileId;

        var result = markReady
            ? certificate.MarkReady(Guid.NewGuid(), Now.AddMinutes(1))
            : certificate.MarkFailed(Now.AddMinutes(1));

        result.IsError.Should().BeTrue();
        result.FirstError.Type.Should().Be(ErrorType.Conflict);
        result.FirstError.Code.Should().Be("Certificates.InvalidTransition");
        certificate.Status.Should().Be(status);
        certificate.FileId.Should().Be(previousFileId);
        Snapshot(certificate).Should().Be(snapshot);
        certificate.DomainEvents.Should().BeEmpty();
    }

    private static Certificate Request() =>
        Certificate.Request(Guid.NewGuid(), "Ada", "Achievement", "ada@example.com").Value;

    private static (Guid Id, Guid UserId, string Recipient, string Title, string Email) Snapshot(Certificate certificate) =>
        (certificate.Id, certificate.UserId, certificate.RecipientName, certificate.Title, certificate.RequesterEmail);
}
