using ErrorOr;
using ModularMonolith.Shared.Application.Abstractions;

namespace ModularMonolith.Modules.Administration.Features.ReplayDeadLetter;

public sealed record ReplayDeadLetterCommand(Guid MessageId) : ICommand<Success>;
