using ErrorOr;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Application.Ports;

namespace ModularMonolith.Modules.Administration.Features.ReplayDeadLetter;

internal sealed class ReplayDeadLetterCommandHandler(IOutboxDeadLetterService deadLetters)
    : ICommandHandler<ReplayDeadLetterCommand, Success>
{
    public Task<ErrorOr<Success>> Handle(ReplayDeadLetterCommand command, CancellationToken ct) =>
        deadLetters.ReplayAsync(command.MessageId, ct);
}
