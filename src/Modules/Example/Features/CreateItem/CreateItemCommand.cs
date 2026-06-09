using ModularMonolith.Shared.Application.Abstractions;

namespace ModularMonolith.Modules.Example.Features.CreateItem;

public sealed record CreateItemCommand(string Name) : ICommand<CreateItemResponse>, IAuditableCommand;
