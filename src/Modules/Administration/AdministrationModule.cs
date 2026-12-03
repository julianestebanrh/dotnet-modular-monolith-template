using Microsoft.Extensions.DependencyInjection;
using ErrorOr;
using FluentValidation;
using ModularMonolith.Modules.Administration.Features.GetAllUsers;
using ModularMonolith.Modules.Administration.Features.GetDeadLetters;
using ModularMonolith.Modules.Administration.Features.ReplayDeadLetter;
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

        // Outbox dead letters — never cached: operators must see the current state
        services.AddQueryHandler<GetDeadLettersQuery, IReadOnlyList<DeadLetterMessageDto>, GetDeadLettersQueryHandler>();
        services.AddCommandHandler<ReplayDeadLetterCommand, Success, ReplayDeadLetterCommandHandler>();
        services.AddScoped<IValidator<ReplayDeadLetterCommand>, ReplayDeadLetterCommandValidator>();

        // Register all IEndpoint implementations in this assembly
        services.AddEndpoints(typeof(AdministrationModule).Assembly);

        return services;
    }
}
