using ErrorOr;
using ModularMonolith.Shared.Application.Abstractions;

namespace ModularMonolith.Modules.Example.Features.PublishItem;

public sealed record PublishItemCommand(Guid ItemId) : ICommand<Success>;
