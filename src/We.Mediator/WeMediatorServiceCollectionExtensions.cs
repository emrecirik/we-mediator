using System.Reflection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using We.Mediator;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>Registers We.Mediator in an <see cref="IServiceCollection"/>.</summary>
public static class WeMediatorServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="IMediator"/>, <see cref="ISender"/> and <see cref="IPublisher"/>, the handlers, pre/post processors
    /// and exception handlers/actions found in the configured assemblies, and the configured pipeline behaviors.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configure">Configures the assemblies to scan, behaviors, publish strategy and lifetime.</param>
    /// <returns>The same service collection, for chaining.</returns>
    /// <exception cref="InvalidOperationException">
    /// Two different handlers are found for the same request or stream request type, or
    /// <see cref="WeMediatorOptions.ValidateHandlers"/> is set and a request type has no handler.
    /// </exception>
    public static IServiceCollection AddWeMediator(this IServiceCollection services, Action<WeMediatorOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);

        var options = new WeMediatorOptions();
        configure(options);
        var lifetime = options.Lifetime;

        services.TryAdd(new ServiceDescriptor(typeof(IMediator), sp => new Mediator(sp, options), lifetime));
        services.TryAdd(new ServiceDescriptor(typeof(ISender), sp => sp.GetRequiredService<IMediator>(), lifetime));
        services.TryAdd(new ServiceDescriptor(typeof(IPublisher), sp => sp.GetRequiredService<IMediator>(), lifetime));

        if (options.NotificationPublisherType is { } publisherType)
        {
            services.TryAdd(new ServiceDescriptor(typeof(INotificationPublisher), publisherType, lifetime));
        }

        var types = options.Assemblies.SelectMany(LoadableTypes).ToArray();
        foreach (var type in types)
        {
            if (!type.IsClass || type.IsAbstract)
            {
                continue;
            }

            foreach (var iface in type.GetInterfaces())
            {
                if (!iface.IsGenericType)
                {
                    continue;
                }

                var definition = iface.GetGenericTypeDefinition();
                var isProcessor = definition == typeof(IRequestPreProcessor<>) || definition == typeof(IRequestPostProcessor<,>)
                    || definition == typeof(IRequestExceptionHandler<,,>) || definition == typeof(IRequestExceptionAction<,>);
                if (type.ContainsGenericParameters)
                {
                    // Open generic handlers cannot be closed safely for arbitrary requests (constraints), so they are skipped.
                    // Open processors whose type parameters map one-to-one onto the interface are registered open; the container closes them per request.
                    if (isProcessor && iface.GetGenericArguments().SequenceEqual(type.GetGenericArguments()))
                    {
                        services.TryAddEnumerable(new ServiceDescriptor(definition, type, lifetime));
                    }
                }
                else if (definition == typeof(INotificationHandler<>) || isProcessor)
                {
                    services.TryAddEnumerable(new ServiceDescriptor(iface, type, lifetime));
                }
                else if (definition == typeof(IRequestHandler<,>) || definition == typeof(IStreamRequestHandler<,>))
                {
                    AddSingleHandler(services, iface, type, lifetime);
                }
            }
        }

        foreach (var (serviceType, implementationType) in options.Behaviors)
        {
            services.Add(new ServiceDescriptor(serviceType, implementationType, lifetime));
        }

        if (options.ValidateHandlers)
        {
            ValidateHandlers(services, types);
        }

        return services;
    }

    private static void ValidateHandlers(IServiceCollection services, IEnumerable<Type> types)
    {
        var missing = (
            from type in types
            where !type.IsAbstract && !type.ContainsGenericParameters
            from iface in type.GetInterfaces()
            where iface.IsGenericType
            let definition = iface.GetGenericTypeDefinition()
            let handler = definition == typeof(IRequest<>) ? typeof(IRequestHandler<,>)
                : definition == typeof(IStreamRequest<>) ? typeof(IStreamRequestHandler<,>)
                : null
            where handler is not null
            let serviceType = handler.MakeGenericType(type, iface.GetGenericArguments()[0])
            where !services.Any(d => d.ServiceType == serviceType)
            select type.FullName).ToList();

        if (missing.Count > 0)
        {
            throw new InvalidOperationException(
                $"No handler is registered for {missing.Count} request type(s): {string.Join(", ", missing)}. " +
                "Implement a handler in a scanned assembly, or register it before AddWeMediator.");
        }
    }

    private static void AddSingleHandler(IServiceCollection services, Type serviceType, Type implementationType, ServiceLifetime lifetime)
    {
        var existing = services.FirstOrDefault(d => d.ServiceType == serviceType);
        if (existing is null)
        {
            services.Add(new ServiceDescriptor(serviceType, implementationType, lifetime));
            return;
        }

        if (existing.ImplementationType == implementationType)
        {
            return;
        }

        var requestType = serviceType.GetGenericArguments()[0];
        throw new InvalidOperationException(
            $"Request type '{requestType.FullName}' has more than one handler: " +
            $"'{existing.ImplementationType?.FullName ?? "(factory or instance)"}' and '{implementationType.FullName}'. A request must have exactly one handler.");
    }

    private static IEnumerable<Type> LoadableTypes(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            return ex.Types.Where(t => t is not null)!;
        }
    }
}
