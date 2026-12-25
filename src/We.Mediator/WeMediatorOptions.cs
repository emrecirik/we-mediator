using System.Reflection;
using Microsoft.Extensions.DependencyInjection;

namespace We.Mediator;

/// <summary>Configures <see cref="WeMediatorServiceCollectionExtensions.AddWeMediator"/>.</summary>
public sealed class WeMediatorOptions
{
    internal List<Assembly> Assemblies { get; } = [];

    // Open generic or closed request and stream behaviors, in registration order (first = outermost).
    internal List<(Type ServiceType, Type ImplementationType)> Behaviors { get; } = [];

    internal Type? NotificationPublisherType { get; private set; }

    /// <summary>How notifications are delivered to their handlers. Default: <see cref="NotificationPublishStrategy.Sequential"/>.</summary>
    public NotificationPublishStrategy PublishStrategy { get; set; } = NotificationPublishStrategy.Sequential;

    /// <summary>Lifetime of the mediator, the scanned handlers and the behaviors. Default: <see cref="ServiceLifetime.Transient"/>.</summary>
    public ServiceLifetime Lifetime { get; set; } = ServiceLifetime.Transient;

    /// <summary>
    /// When <see langword="true"/>, registration throws an <see cref="InvalidOperationException"/> listing every request and
    /// stream request type in the scanned assemblies that has no handler, instead of failing at the first call.
    /// Handlers registered by hand must be added before <c>AddWeMediator</c>. Default: <see langword="false"/>.
    /// </summary>
    public bool ValidateHandlers { get; set; }

    /// <summary>Registers every request, notification and stream handler, pre/post processor and exception handler/action found in <paramref name="assembly"/>.</summary>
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

    /// <summary>Registers every handler, processor and exception handler/action found in the assembly that defines <typeparamref name="T"/>.</summary>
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
    public WeMediatorOptions AddOpenBehavior(Type openGenericBehaviorType) =>
        AddOpen(typeof(IPipelineBehavior<,>), openGenericBehaviorType, nameof(openGenericBehaviorType));

    /// <summary>
    /// Adds an open generic stream behavior such as <c>typeof(StreamLoggingBehavior&lt;,&gt;)</c> for every stream request.
    /// Stream behaviors run in registration order: the first registered is the outermost.
    /// </summary>
    /// <param name="openGenericBehaviorType">An open generic type with two type parameters that implements <see cref="IStreamPipelineBehavior{TRequest, TResponse}"/>.</param>
    /// <returns>These options, for chaining.</returns>
    /// <exception cref="ArgumentException">The type is not an open generic implementation of <see cref="IStreamPipelineBehavior{TRequest, TResponse}"/>.</exception>
    public WeMediatorOptions AddOpenStreamBehavior(Type openGenericBehaviorType) =>
        AddOpen(typeof(IStreamPipelineBehavior<,>), openGenericBehaviorType, nameof(openGenericBehaviorType));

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

    /// <summary>Adds a stream behavior for one stream request/item pair. Stream behaviors run in registration order: the first registered is the outermost.</summary>
    /// <typeparam name="TRequest">The stream request type.</typeparam>
    /// <typeparam name="TResponse">The item type.</typeparam>
    /// <typeparam name="TBehavior">The stream behavior implementation.</typeparam>
    /// <returns>These options, for chaining.</returns>
    public WeMediatorOptions AddStreamBehavior<TRequest, TResponse, TBehavior>()
        where TRequest : notnull
        where TBehavior : class, IStreamPipelineBehavior<TRequest, TResponse>
    {
        Behaviors.Add((typeof(IStreamPipelineBehavior<TRequest, TResponse>), typeof(TBehavior)));
        return this;
    }

    /// <summary>
    /// Delivers notifications with <typeparamref name="TPublisher"/> instead of <see cref="PublishStrategy"/>. The publisher
    /// is resolved from the container with <see cref="Lifetime"/>, so it can take dependencies.
    /// </summary>
    /// <typeparam name="TPublisher">The publisher implementation.</typeparam>
    /// <returns>These options, for chaining.</returns>
    public WeMediatorOptions UseNotificationPublisher<TPublisher>()
        where TPublisher : class, INotificationPublisher
    {
        NotificationPublisherType = typeof(TPublisher);
        return this;
    }

    private WeMediatorOptions AddOpen(Type serviceDefinition, Type implementationType, string paramName)
    {
        ArgumentNullException.ThrowIfNull(implementationType, paramName);
        if (!implementationType.IsGenericTypeDefinition
            || implementationType.GetGenericArguments().Length != 2
            || !implementationType.GetInterfaces().Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == serviceDefinition))
        {
            throw new ArgumentException(
                $"'{implementationType.FullName}' must be an open generic type with two type parameters that implements {serviceDefinition.Name.Split('`')[0]}<TRequest, TResponse>.",
                paramName);
        }

        Behaviors.Add((serviceDefinition, implementationType));
        return this;
    }
}
