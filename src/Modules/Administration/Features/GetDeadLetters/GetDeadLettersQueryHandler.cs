using ErrorOr;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Application.Ports;

namespace ModularMonolith.Modules.Administration.Features.GetDeadLetters;

internal sealed class GetDeadLettersQueryHandler(IOutboxDeadLetterService deadLetters)
    : IQueryHandler<GetDeadLettersQuery, IReadOnlyList<DeadLetterMessageDto>>
{
    public const int MaxTake = 200;

    public async Task<ErrorOr<IReadOnlyList<DeadLetterMessageDto>>> Handle(GetDeadLettersQuery query, CancellationToken ct)
    {
        if (query.Take is < 1 or > MaxTake)
            return Error.Validation("Take", $"Take must be between 1 and {MaxTake}.");

        var result = await deadLetters.ListAsync(query.Take, ct);
        return ErrorOrFactory.From(result);
    }
}
