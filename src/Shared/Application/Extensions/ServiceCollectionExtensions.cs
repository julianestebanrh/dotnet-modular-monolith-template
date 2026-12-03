using System.Reflection;
using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Application.Pipeline;
using ModularMonolith.Shared.Application.Ports;

namespace ModularMonolith.Shared.Application.Extensions;

public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registers a command handler with the full decorator stack. Requires <see cref="IAuditLogService"/>:
    /// a host without it fails on resolution instead of silently skipping the audit.
    /// Runtime order (outermost first): Audit → Logging → Validation → Handler
    /// </summary>
    public static IServiceCollection AddCommandHandler<TCommand, TResult, THandler>(
        this IServiceCollection services)
        where TCommand : ICommand<TResult>
        where THandler : class, ICommandHandler<TCommand, TResult>
    {
        services.AddScoped<THandler>();

        services.AddScoped<ICommandHandler<TCommand, TResult>>(sp =>
        {
            ICommandHandler<TCommand, TResult> handler = sp.GetRequiredService<THandler>();

            // Innermost: handler
            // Then wrap Validation
            handler = new ValidationCommandHandlerDecorator<TCommand, TResult>(
                handler,
                sp.GetServices<IValidator<TCommand>>());

            // Then wrap Logging
            handler = new LoggingCommandHandlerDecorator<TCommand, TResult>(
                handler,
                sp.GetRequiredService<ILogger<LoggingCommandHandlerDecorator<TCommand, TResult>>>());

            // Outermost: Audit
            handler = new AuditCommandHandlerDecorator<TCommand, TResult>(
                handler,
                sp.GetRequiredService<IAuditLogService>(),
                sp.GetService<ICurrentUser>(),
                sp.GetRequiredService<ILogger<AuditCommandHandlerDecorator<TCommand, TResult>>>());

            return handler;
        });

        return services;
    }

    /// <summary>
    /// Registers a query handler with the decorator stack:
    /// QueryLoggingDecorator → Handler (innermost)
    /// </summary>
    public static IServiceCollection AddQueryHandler<TQuery, TResult, THandler>(
        this IServiceCollection services)
        where TQuery : IQuery<TResult>
        where THandler : class, IQueryHandler<TQuery, TResult>
    {
        services.AddScoped<THandler>();

        services.AddScoped<IQueryHandler<TQuery, TResult>>(sp =>
        {
            IQueryHandler<TQuery, TResult> handler = sp.GetRequiredService<THandler>();

            handler = new QueryLoggingDecorator<TQuery, TResult>(
                handler,
                sp.GetRequiredService<ILogger<QueryLoggingDecorator<TQuery, TResult>>>());

            return handler;
        });

        return services;
    }

    /// <summary>
    /// Registers a query handler with caching + logging decorators.
    /// Pipeline order (outermost first): Cache → Logging → Handler
    /// TQuery must implement ICacheableQuery&lt;TResult&gt; and provide CacheKey + CacheDuration.
    /// </summary>
    public static IServiceCollection AddCachedQueryHandler<TQuery, TResult, THandler>(
        this IServiceCollection services)
        where TQuery : ICacheableQuery<TResult>
        where THandler : class, IQueryHandler<TQuery, TResult>
    {
        services.AddScoped<THandler>();

        services.AddScoped<IQueryHandler<TQuery, TResult>>(sp =>
        {
            IQueryHandler<TQuery, TResult> handler = sp.GetRequiredService<THandler>();

            handler = new QueryLoggingDecorator<TQuery, TResult>(
                handler,
                sp.GetRequiredService<ILogger<QueryLoggingDecorator<TQuery, TResult>>>());

            handler = new CachingQueryHandlerDecorator<TQuery, TResult>(
                handler,
                sp.GetRequiredKeyedService<ICacheService>(CacheServiceKeys.BestEffort),
                sp.GetRequiredService<ILogger<CachingQueryHandlerDecorator<TQuery, TResult>>>());

            return handler;
        });

        return services;
    }

    /// <summary>
    /// Scans the given assembly for all non-abstract IEndpoint implementations and registers them as Transient.
    /// </summary>
    public static IServiceCollection AddEndpoints(this IServiceCollection services, Assembly assembly)
    {
        var endpointTypes = assembly.GetTypes()
            .Where(t => t is { IsAbstract: false, IsInterface: false }
                     && t.IsAssignableTo(typeof(IEndpoint)));

        foreach (var type in endpointTypes)
            services.AddTransient(typeof(IEndpoint), type);

        return services;
    }
}
