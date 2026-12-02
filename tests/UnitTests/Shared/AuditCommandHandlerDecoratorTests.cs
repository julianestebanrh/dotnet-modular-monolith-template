using ErrorOr;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Application.Pipeline;
using ModularMonolith.Shared.Application.Ports;
using NSubstitute;
using NSubstitute.Core;

namespace ModularMonolith.UnitTests.Shared;

// Commands declared at namespace scope so Castle DynamicProxy / NSubstitute can proxy them.
internal sealed record AuditableDefaultCommand(
    string Name,
    [property: SensitiveData] string Secret) : ICommand<string>;

internal sealed record SkipAuditTestCommand(string Value) : ICommand<string>, ISkipAudit;

internal sealed record SensitiveDefaultCommand(
    string Email,
    [property: SensitiveData] string Password) : ICommand<string>;

public sealed class AuditCommandHandlerDecoratorTests
{
    // ── Helpers ───────────────────────────────────────────────────────────────

    /// <summary>
    /// Returns a closure that yields the <c>data</c> argument of the first <c>LogAsync</c>
    /// call observed on the supplied mock. Using <c>WhenForAnyArgs..Do</c> avoids
    /// NSubstitute's expression-tree <c>Arg.Is</c> overload (which can't represent
    /// pattern matches or out-vars in older C# expression trees).
    /// </summary>
    private static Func<object?> CaptureAuditDataArg(IAuditLogService auditLog)
    {
        object? captured = null;
        auditLog.WhenForAnyArgs(a => a.LogAsync(
                default!, default!, default, default!, default!, default!))
            .Do(call => captured = call.Args()[3]);
        return () => captured;
    }

    // ── Default-on behavior ────────────────────────────────────────────────────

    [Fact]
    public async Task Handle_WhenCommandDoesNotOptOut_AuditsByDefault()
    {
        // Arrange
        var inner = Substitute.For<ICommandHandler<AuditableDefaultCommand, string>>();
        var auditLog = Substitute.For<IAuditLogService>();
        var decorator = new AuditCommandHandlerDecorator<AuditableDefaultCommand, string>(
            inner, auditLog, currentUser: null);

        inner.Handle(Arg.Any<AuditableDefaultCommand>(), Arg.Any<CancellationToken>())
            .Returns(ErrorOrFactory.From("ok"));

        // Act
        var result = await decorator.Handle(new AuditableDefaultCommand("alpha", "shh"), CancellationToken.None);

        // Assert
        result.IsError.Should().BeFalse();
        await auditLog.Received(1).LogAsync(
            action: "AuditableDefaultCommand",
            entityType: "AuditableDefaultCommand",
            userId: Arg.Any<Guid>(),
            data: Arg.Any<object>(),
            outcome: "success",
            ct: Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handle_WhenCommandImplementsISkipAudit_DoesNotAudit()
    {
        // Arrange
        var inner = Substitute.For<ICommandHandler<SkipAuditTestCommand, string>>();
        var auditLog = Substitute.For<IAuditLogService>();
        var decorator = new AuditCommandHandlerDecorator<SkipAuditTestCommand, string>(
            inner, auditLog, currentUser: null);

        inner.Handle(Arg.Any<SkipAuditTestCommand>(), Arg.Any<CancellationToken>())
            .Returns(ErrorOrFactory.From("ok"));

        // Act
        await decorator.Handle(new SkipAuditTestCommand("value"), CancellationToken.None);

        // Assert
        await auditLog.DidNotReceiveWithAnyArgs()
            .LogAsync(default!, default!, default, default!, default!, default!);
    }

    [Fact]
    public async Task Handle_WhenAuditLogNotRegistered_StillReturnsInnerResult()
    {
        // Arrange — auditLog is null (the default in DI when not registered)
        var inner = Substitute.For<ICommandHandler<AuditableDefaultCommand, string>>();
        var decorator = new AuditCommandHandlerDecorator<AuditableDefaultCommand, string>(
            inner, auditLog: null, currentUser: null);

        inner.Handle(Arg.Any<AuditableDefaultCommand>(), Arg.Any<CancellationToken>())
            .Returns(ErrorOrFactory.From("ok"));

        // Act
        var result = await decorator.Handle(new AuditableDefaultCommand("alpha", "shh"), CancellationToken.None);

        // Assert
        result.IsError.Should().BeFalse();
        result.Value.Should().Be("ok");
    }

    // ── Failure auditing (REQ-AL-01: BOTH success and failure are audited) ───

    [Fact]
    public async Task Handle_WhenInnerReturnsError_AuditsWithFailureOutcome()
    {
        // Arrange
        var inner = Substitute.For<ICommandHandler<AuditableDefaultCommand, string>>();
        var auditLog = Substitute.For<IAuditLogService>();
        var decorator = new AuditCommandHandlerDecorator<AuditableDefaultCommand, string>(
            inner, auditLog, currentUser: null);

        ErrorOr<string> errorResult = Error.Validation("test.failure", "intentional");
        inner.Handle(Arg.Any<AuditableDefaultCommand>(), Arg.Any<CancellationToken>())
            .Returns(errorResult);

        // Act
        var result = await decorator.Handle(new AuditableDefaultCommand("alpha", "shh"), CancellationToken.None);

        // Assert — decorator MUST still audit the failure
        result.IsError.Should().BeTrue();
        await auditLog.Received(1).LogAsync(
            action: "AuditableDefaultCommand",
            entityType: "AuditableDefaultCommand",
            userId: Arg.Any<Guid>(),
            data: Arg.Any<object>(),
            outcome: "failure",
            ct: Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handle_WhenInnerReturnsSuccess_AuditsWithSuccessOutcome()
    {
        // Arrange
        var inner = Substitute.For<ICommandHandler<AuditableDefaultCommand, string>>();
        var auditLog = Substitute.For<IAuditLogService>();
        var decorator = new AuditCommandHandlerDecorator<AuditableDefaultCommand, string>(
            inner, auditLog, currentUser: null);

        inner.Handle(Arg.Any<AuditableDefaultCommand>(), Arg.Any<CancellationToken>())
            .Returns(ErrorOrFactory.From("ok"));

        // Act
        await decorator.Handle(new AuditableDefaultCommand("alpha", "shh"), CancellationToken.None);

        // Assert
        await auditLog.Received(1).LogAsync(
            action: Arg.Any<string>(),
            entityType: Arg.Any<string>(),
            userId: Arg.Any<Guid>(),
            data: Arg.Any<object>(),
            outcome: "success",
            ct: Arg.Any<CancellationToken>());
    }

    // ── Redaction (REQ-AL-02) ─────────────────────────────────────────────────

    [Fact]
    public async Task Handle_WhenCommandHasSensitiveData_PassesRedactedDataToAuditLog()
    {
        // Arrange
        var inner = Substitute.For<ICommandHandler<SensitiveDefaultCommand, string>>();
        var auditLog = Substitute.For<IAuditLogService>();
        var captureBox = CaptureAuditDataArg(auditLog);
        var decorator = new AuditCommandHandlerDecorator<SensitiveDefaultCommand, string>(
            inner, auditLog, currentUser: null);

        inner.Handle(Arg.Any<SensitiveDefaultCommand>(), Arg.Any<CancellationToken>())
            .Returns(ErrorOrFactory.From("ok"));

        const string plaintextPassword = "PlaintextP@ssw0rd!";
        var command = new SensitiveDefaultCommand("user@example.com", plaintextPassword);

        // Act
        await decorator.Handle(command, CancellationToken.None);

        // Assert — captured data is a dict with Password replaced, plaintext nowhere
        var captured = (IReadOnlyDictionary<string, object?>?)captureBox();
        captured.Should().NotBeNull();
        captured.Should().ContainKey("Password");
        captured!["Password"].Should().Be("***REDACTED***");

        var allValues = captured.Values.Select(v => v?.ToString() ?? string.Empty).ToList();
        allValues.Should().NotContain(plaintextPassword);
    }

    [Fact]
    public async Task Handle_WhenCommandHasSensitiveData_PreservesNonSensitiveValuesInAuditDict()
    {
        // Arrange
        var inner = Substitute.For<ICommandHandler<SensitiveDefaultCommand, string>>();
        var auditLog = Substitute.For<IAuditLogService>();
        var captureBox = CaptureAuditDataArg(auditLog);
        var decorator = new AuditCommandHandlerDecorator<SensitiveDefaultCommand, string>(
            inner, auditLog, currentUser: null);

        inner.Handle(Arg.Any<SensitiveDefaultCommand>(), Arg.Any<CancellationToken>())
            .Returns(ErrorOrFactory.From("ok"));

        var command = new SensitiveDefaultCommand("user@example.com", "PlaintextP@ssw0rd!");

        // Act
        await decorator.Handle(command, CancellationToken.None);

        // Assert
        var captured = (IReadOnlyDictionary<string, object?>?)captureBox();
        captured.Should().NotBeNull();
        captured.Should().ContainKey("Email");
        captured!["Email"].Should().Be("user@example.com");
    }

    // ── User identity propagation ──────────────────────────────────────────────

    [Fact]
    public async Task Handle_WhenCurrentUserIsPresent_PassesUserIdToAuditLog()
    {
        // Arrange
        var inner = Substitute.For<ICommandHandler<AuditableDefaultCommand, string>>();
        var auditLog = Substitute.For<IAuditLogService>();
        var currentUser = Substitute.For<ICurrentUser>();
        var userId = Guid.NewGuid();
        currentUser.UserId.Returns(userId);

        var decorator = new AuditCommandHandlerDecorator<AuditableDefaultCommand, string>(
            inner, auditLog, currentUser);

        inner.Handle(Arg.Any<AuditableDefaultCommand>(), Arg.Any<CancellationToken>())
            .Returns(ErrorOrFactory.From("ok"));

        // Act
        await decorator.Handle(new AuditableDefaultCommand("alpha", "shh"), CancellationToken.None);

        // Assert
        await auditLog.Received(1).LogAsync(
            action: Arg.Any<string>(),
            entityType: Arg.Any<string>(),
            userId: userId,
            data: Arg.Any<object>(),
            outcome: Arg.Any<string>(),
            ct: Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handle_WhenCurrentUserIsNull_PassesEmptyGuidAsUserId()
    {
        // Arrange — anonymous context, e.g. unauthenticated endpoint
        var inner = Substitute.For<ICommandHandler<AuditableDefaultCommand, string>>();
        var auditLog = Substitute.For<IAuditLogService>();
        var decorator = new AuditCommandHandlerDecorator<AuditableDefaultCommand, string>(
            inner, auditLog, currentUser: null);

        inner.Handle(Arg.Any<AuditableDefaultCommand>(), Arg.Any<CancellationToken>())
            .Returns(ErrorOrFactory.From("ok"));

        // Act
        await decorator.Handle(new AuditableDefaultCommand("alpha", "shh"), CancellationToken.None);

        // Assert
        await auditLog.Received(1).LogAsync(
            action: Arg.Any<string>(),
            entityType: Arg.Any<string>(),
            userId: Guid.Empty,
            data: Arg.Any<object>(),
            outcome: Arg.Any<string>(),
            ct: Arg.Any<CancellationToken>());
    }

    // ── Pipeline ordering ─────────────────────────────────────────────────────

    [Fact]
    public async Task Handle_Always_InvokesInnerHandlerExactlyOnce()
    {
        // Arrange
        var inner = Substitute.For<ICommandHandler<AuditableDefaultCommand, string>>();
        var auditLog = Substitute.For<IAuditLogService>();
        var decorator = new AuditCommandHandlerDecorator<AuditableDefaultCommand, string>(
            inner, auditLog, currentUser: null);

        inner.Handle(Arg.Any<AuditableDefaultCommand>(), Arg.Any<CancellationToken>())
            .Returns(ErrorOrFactory.From("ok"));

        var command = new AuditableDefaultCommand("alpha", "shh");

        // Act
        await decorator.Handle(command, CancellationToken.None);

        // Assert — inner is called exactly once with the same command
        await inner.Received(1).Handle(command, Arg.Any<CancellationToken>());
    }

    // ── Best-effort auditing: a committed command is never undone by its audit ──

    [Fact]
    public async Task Handle_WhenAuditWriteFails_ReturnsTheCommandResult()
    {
        var inner = Substitute.For<ICommandHandler<AuditableDefaultCommand, string>>();
        var auditLog = Substitute.For<IAuditLogService>();
        var decorator = new AuditCommandHandlerDecorator<AuditableDefaultCommand, string>(
            inner, auditLog, currentUser: null);
        ErrorOr<string> ok = "done";
        inner.Handle(Arg.Any<AuditableDefaultCommand>(), Arg.Any<CancellationToken>()).Returns(ok);
        auditLog.LogAsync(default!, default!, default, default!, default!, default)
            .ReturnsForAnyArgs<Task>(_ => throw new InvalidOperationException("audit store down"));

        var result = await decorator.Handle(new AuditableDefaultCommand("alpha", "shh"), CancellationToken.None);

        result.IsError.Should().BeFalse();
        result.Value.Should().Be("done");
    }

    [Fact]
    public async Task Handle_WhenRequestIsCancelledAfterCommit_StillAuditsWithAnUncancelledToken()
    {
        var inner = Substitute.For<ICommandHandler<AuditableDefaultCommand, string>>();
        var auditLog = Substitute.For<IAuditLogService>();
        var decorator = new AuditCommandHandlerDecorator<AuditableDefaultCommand, string>(
            inner, auditLog, currentUser: null);
        using var cts = new CancellationTokenSource();
        ErrorOr<string> ok = "done";
        inner.Handle(Arg.Any<AuditableDefaultCommand>(), Arg.Any<CancellationToken>())
            .Returns(_ => { cts.Cancel(); return ok; });

        await decorator.Handle(new AuditableDefaultCommand("alpha", "shh"), cts.Token);

        await auditLog.Received(1).LogAsync(
            action: Arg.Any<string>(),
            entityType: Arg.Any<string>(),
            userId: Arg.Any<Guid>(),
            data: Arg.Any<object>(),
            outcome: "success",
            ct: Arg.Is<CancellationToken>(t => !t.IsCancellationRequested));
    }

    [Fact]
    public async Task Handle_WhenInnerThrows_AuditsFailureAndRethrows()
    {
        var inner = Substitute.For<ICommandHandler<AuditableDefaultCommand, string>>();
        var auditLog = Substitute.For<IAuditLogService>();
        var decorator = new AuditCommandHandlerDecorator<AuditableDefaultCommand, string>(
            inner, auditLog, currentUser: null);
        inner.Handle(Arg.Any<AuditableDefaultCommand>(), Arg.Any<CancellationToken>())
            .Returns<ErrorOr<string>>(_ => throw new InvalidOperationException("boom"));

        var act = () => decorator.Handle(new AuditableDefaultCommand("alpha", "shh"), CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>();
        await auditLog.Received(1).LogAsync(
            action: Arg.Any<string>(),
            entityType: Arg.Any<string>(),
            userId: Arg.Any<Guid>(),
            data: Arg.Any<object>(),
            outcome: "failure",
            ct: Arg.Any<CancellationToken>());
    }
}
