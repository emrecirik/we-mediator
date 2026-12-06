using System.Reflection;
using Microsoft.Extensions.DependencyInjection;

namespace We.Mediator;

/// <summary>Configures <see cref="WeMediatorServiceCollectionExtensions.AddWeMediator"/>.</summary>
public sealed class WeMediatorOptions
{
    internal List<Assembly> Assemblies { get; } = [];

    // Open generic or closed behaviors, in registration order (first = outermost).
    internal List<(Type ServiceType, Type ImplementationType)> Behaviors { get; } = [];

    /// <summary>How notifications are delivered to their handlers. Default: <see cref="NotificationPublishStrategy.Sequential"/>.</summary>
    public NotificationPublishStrategy PublishStrategy { get; set; } = NotificationPublishStrategy.Sequential;

    /// <summary>Lifetime of the mediator, the scanned handlers and the behaviors. Default: <see cref="ServiceLifetime.Transient"/>.</summary>
    public ServiceLifetime Lifetime { get; set; } = ServiceLifetime.Transient;

    /// <summary>Registers every request, notification and stream handler found in <paramref name="assembly"/>.</summary>
    /// <param name="assembly">The assembly to scan.</param>
    /// <returns>These options, for chaining.</returns>
    public WeMediatorOptions RegisterServicesFromAssembly(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        if (!Assemblies.Contains(assembly))
        {
            Assemblies.Add(assembly);
        }

        return this;
    }

    /// <summary>Registers every request, notification and stream handler found in the assembly that defines <typeparamref name="T"/>.</summary>
    /// <typeparam name="T">Any type from the assembly to scan.</typeparam>
    /// <returns>These options, for chaining.</returns>
    public WeMediatorOptions RegisterServicesFromAssemblyContaining<T>() => RegisterServicesFromAssembly(typeof(T).Assembly);

    /// <summary>
    /// Adds an open generic pipeline behavior such as <c>typeof(LoggingBehavior&lt;,&gt;)</c> for every request.
    /// Behaviors run in registration order: the first registered is the outermost.
    /// </summary>
    /// <param name="openGenericBehaviorType">An open generic type with two type parameters that implements <see cref="IPipelineBehavior{TRequest, TResponse}"/>.</param>
    /// <returns>These options, for chaining.</returns>
    /// <exception cref="ArgumentException">The type is not an open generic implementation of <see cref="IPipelineBehavior{TRequest, TResponse}"/>.</exception>
    public WeMediatorOptions AddOpenBehavior(Type openGenericBehaviorType)
    {
        ArgumentNullException.ThrowIfNull(openGenericBehaviorType);
        if (!openGenericBehaviorType.IsGenericTypeDefinition
            || openGenericBehaviorType.GetGenericArguments().Length != 2
            || !openGenericBehaviorType.GetInterfaces().Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IPipelineBehavior<,>)))
        {
            throw new ArgumentException(
                $"'{openGenericBehaviorType.FullName}' must be an open generic type with two type parameters that implements IPipelineBehavior<TRequest, TResponse>.",
                nameof(openGenericBehaviorType));
        }

        Behaviors.Add((typeof(IPipelineBehavior<,>), openGenericBehaviorType));
        return this;
    }

    /// <summary>Adds a pipeline behavior for one request/response pair. Behaviors run in registration order: the first registered is the outermost.</summary>
    /// <typeparam name="TRequest">The request type.</typeparam>
    /// <typeparam name="TResponse">The response type.</typeparam>
    /// <typeparam name="TBehavior">The behavior implementation.</typeparam>
    /// <returns>These options, for chaining.</returns>
    public WeMediatorOptions AddBehavior<TRequest, TResponse, TBehavior>()
        where TRequest : notnull
        where TBehavior : class, IPipelineBehavior<TRequest, TResponse>
    {
        Behaviors.Add((typeof(IPipelineBehavior<TRequest, TResponse>), typeof(TBehavior)));
        return this;
    }
}
