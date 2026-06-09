using Microsoft.AspNetCore.Routing;

namespace ModularMonolith.Shared.Application.Abstractions;

public interface IEndpoint
{
    void MapEndpoint(IEndpointRouteBuilder app);
}
