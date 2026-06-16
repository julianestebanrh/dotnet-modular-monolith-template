using ErrorOr;
using FluentValidation;
using Mapster;
using MapsterMapper;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.FeatureManagement;
using ModularMonolith.Modules.Example.Application;
using ModularMonolith.Modules.Example.Features.CreateItem;
using ModularMonolith.Modules.Example.Features.DeleteItem;
using ModularMonolith.Modules.Example.Features.GetItems;
#if (Saga)
using ModularMonolith.Modules.Example.Features.PublishItem;
#endif
using ModularMonolith.Modules.Example.Infrastructure;
using ModularMonolith.Modules.Example.Infrastructure.Persistence;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Application.Extensions;
using ModularMonolith.Shared.Application.Pagination;
using ModularMonolith.Shared.Application.Ports;
using ModularMonolith.Shared.Infrastructure.Outbox;
#if (Saga)
using ModularMonolith.Shared.Infrastructure.Saga;
#endif

namespace ModularMonolith.Modules.Example;

public static class ExampleModule
{
    public static IServiceCollection AddExampleModule(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        // DbContext — wires the interceptor so domain events are converted to Outbox messages
        services.AddDbContext<ExampleModuleDbContext>((sp, options) =>
        {
            options.UseNpgsql(configuration.GetConnectionString("appdb"))
                   .UseSnakeCaseNamingConvention();
            options.AddInterceptors(sp.GetRequiredService<ConvertDomainEventsToOutboxMessagesInterceptor>());
        });

        // CRITICAL: forward IOutboxContext to Example's DbContext so ProcessOutboxMessagesJob discovers it
        services.AddScoped<IOutboxContext>(sp => sp.GetRequiredService<ExampleModuleDbContext>());

        // Infrastructure services
        services.AddScoped<IItemViewTracker, ItemViewTracker>();

        // Admin port — exposes all items without user isolation filter (admin cross-user reads)
        services.AddScoped<IItemAdminService, ItemAdminService>();

        // Mapster — scan this assembly for IRegister implementations
        TypeAdapterConfig.GlobalSettings.Scan(typeof(ExampleModule).Assembly);
        services.AddSingleton(TypeAdapterConfig.GlobalSettings);
        services.AddScoped<IMapper, ServiceMapper>();

        // Feature management
        services.AddFeatureManagement();

        // Validators
        services.AddScoped<IValidator<CreateItemCommand>, CreateItemCommandValidator>();
        services.AddScoped<IValidator<DeleteItemCommand>, DeleteItemCommandValidator>();

        // Command handlers (with full decorator pipeline: Audit → Logging → Validation → Handler)
        services.AddCommandHandler<CreateItemCommand, CreateItemResponse, CreateItemCommandHandler>();
        services.AddCommandHandler<DeleteItemCommand, Success, DeleteItemCommandHandler>();
#if (Saga)
        services.AddCommandHandler<PublishItemCommand, Success, PublishItemCommandHandler>();
#endif

        // Query handlers (with logging decorator)
        services.AddQueryHandler<GetItemsQuery, PagedResult<ItemSummaryDto>, GetItemsQueryHandler>();

        // Endpoints
        services.AddEndpoints(typeof(ExampleModule).Assembly);

#if (Saga)
        // Event handlers and saga handlers via Scrutor (ISagaHandler<T> : IEventHandler<T>, so both are picked up)
#else
        // Event handlers via Scrutor
#endif
        services.Scan(scan => scan
            .FromAssemblies(typeof(ExampleModule).Assembly)
            .AddClasses(c => c.AssignableTo(typeof(IEventHandler<>)))
            .AsImplementedInterfaces()
            .WithScopedLifetime());

#if (Saga)
        // Saga definitions — Singleton so SagaTimeoutJob can resolve them from a scope
        services.Scan(scan => scan
            .FromAssemblies(typeof(ExampleModule).Assembly)
            .AddClasses(c => c.AssignableTo<ISagaDefinition>())
            .AsImplementedInterfaces()
            .WithSingletonLifetime());
#endif

        return services;
    }

    public static IEndpointRouteBuilder MapExampleEndpoints(this IEndpointRouteBuilder app)
    {
        var endpoints = app.ServiceProvider.GetRequiredService<IEnumerable<IEndpoint>>();
        foreach (var endpoint in endpoints)
            endpoint.MapEndpoint(app);
        return app;
    }
}
