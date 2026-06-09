using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Application.Ports;

namespace ModularMonolith.Modules.Administration.Features.GetAllUsers;

public sealed record GetAllUsersQuery : IQuery<IReadOnlyList<UserDto>>;
