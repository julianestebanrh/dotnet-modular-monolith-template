using ErrorOr;
using ModularMonolith.Modules.Example.Features.CreateItem;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Application.Pipeline;
using ModularMonolith.Shared.Application.Ports;
using NSubstitute;

namespace ModularMonolith.UnitTests.Example;

/// <summary>
/// Regression guard for the production-hardening PR-2 refactor. The
/// <c>IAuditableCommand</c> marker was deleted and audit is now default-on;
/// this test verifies that <see cref="CreateItemCommand"/> (which USED to
/// opt in via <c>, IAuditableCommand</c>) is STILL audited after the
/// interface is gone — by virtue of the default-on path.
/// </summary>
public sealed class CreateItemAuditRegressionTests
{
    [Fact]
    public async Task CreateItem_DoesNotImplementISkipAudit_AuditsByDefault()
    {
        // Arrange
        var inner = Substitute.For<ICommandHandler<CreateItemCommand, CreateItemResponse>>();
        var auditLog = Substitute.For<IAuditLogService>();
        var decorator = new AuditCommandHandlerDecorator<CreateItemCommand, CreateItemResponse>(
            inner, auditLog, currentUser: null);

        inner.Handle(Arg.Any<CreateItemCommand>(), Arg.Any<CancellationToken>())
            .Returns(new CreateItemResponse(Guid.NewGuid()));

        // Sanity — CreateItemCommand must NOT implement ISkipAudit (regression guard)
        typeof(CreateItemCommand).IsAssignableTo(typeof(ISkipAudit))
            .Should().BeFalse("CreateItemCommand must not opt out of audit after IAuditableCommand removal");

        // Act
        await decorator.Handle(new CreateItemCommand("regression-item"), CancellationToken.None);

        // Assert — default-on path: audited even though the command carries no marker
        await auditLog.Received(1).LogAsync(
            action: "CreateItemCommand",
            entityType: "CreateItemCommand",
            userId: Arg.Any<Guid>(),
            data: Arg.Any<object>(),
            outcome: "success",
            ct: Arg.Any<CancellationToken>());
    }
}
