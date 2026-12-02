using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Application.Ports;

namespace ModularMonolith.Modules.Administration.Features.GetDeadLetters;

public sealed record GetDeadLettersQuery(int Take = 50) : IQuery<IReadOnlyList<DeadLetterMessageDto>>;
