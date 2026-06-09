using ErrorOr;
using ModularMonolith.Shared.Application.Abstractions;

namespace ModularMonolith.Modules.Example.Features.DeleteItem;

public sealed record DeleteItemCommand(Guid ItemId) : ICommand<Success>;
