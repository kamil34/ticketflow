using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using TicketFlow.Application.Abstractions;
using TicketFlow.Application.Audit;
using TicketFlow.Application.Common;

namespace TicketFlow.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        var assembly = typeof(DependencyInjection).Assembly;

        // Register every ICommandHandler<,> / IQueryHandler<,> implementation by convention.
        // Open generics (decorators such as CachingQueryHandler<,>) are not handlers themselves.
        var handlerInterfaces = new[] { typeof(ICommandHandler<,>), typeof(IQueryHandler<,>) };
        var registrations = assembly.GetTypes()
            .Where(t => t is { IsAbstract: false, IsInterface: false, IsGenericTypeDefinition: false })
            .SelectMany(t => t.GetInterfaces()
                .Where(i => i.IsGenericType && handlerInterfaces.Contains(i.GetGenericTypeDefinition()))
                .Select(i => (Service: i, Implementation: t)));

        foreach (var (service, implementation) in registrations)
        {
            var queryType = service.GetGenericArguments()[0];
            if (service.GetGenericTypeDefinition() == typeof(IQueryHandler<,>) && typeof(ICachedQuery).IsAssignableFrom(queryType))
            {
                // Endpoints keep injecting IQueryHandler<TQuery, TResponse>; they get the caching decorator around the real handler.
                var decorator = typeof(CachingQueryHandler<,>).MakeGenericType(service.GetGenericArguments());
                services.AddScoped(implementation);
                services.AddScoped(service, sp => ActivatorUtilities.CreateInstance(sp, decorator, sp.GetRequiredService(implementation)));
                continue;
            }

            services.AddScoped(service, implementation);
        }

        services.AddScoped<AuditTrail>();
        services.AddSingleton<EmailTime>();
        services.AddValidatorsFromAssembly(assembly, includeInternalTypes: true);
        return services;
    }
}
