using Microsoft.Extensions.DependencyInjection;
using ModularMonolith.Modules.Administration.Features.GetAllUsers;
using ModularMonolith.Shared.Application.Extensions;
using ModularMonolith.Shared.Application.Pagination;
using ModularMonolith.Shared.Application.Ports;
#if (ExampleModule)
using ModularMonolith.Modules.Administration.Features.GetAllItems;
#endif

namespace ModularMonolith.Modules.Administration;

public static class AdministrationModule
{
    public static IServiceCollection AddAdministrationModule(this IServiceCollection services)
    {
        // GetAllUsers — cached for 5 min; uses AddCachedQueryHandler (Cache → Logging → Handler)
        services.AddCachedQueryHandler<GetAllUsersQuery, PagedResult<UserDto>, GetAllUsersQueryHandler>();

#if (ExampleModule)
        // GetAllItems — registered only when the Example module is included
        services.AddQueryHandler<GetAllItemsQuery, PagedResult<ItemAdminDto>, GetAllItemsQueryHandler>();
#endif

        // Register all IEndpoint implementations in this assembly
        services.AddEndpoints(typeof(AdministrationModule).Assembly);

        return services;
    }
}
