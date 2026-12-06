using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;

namespace We.Mediator;

internal sealed class Mediator(IServiceProvider serviceProvider, WeMediatorOptions options) : IMediator
{
    public Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var wrapper = RequestWrappers<TResponse>.Cache.GetOrAdd(request.GetType(), static type =>
            (RequestWrapper<TResponse>)Activator.CreateInstance(typeof(RequestWrapper<,>).MakeGenericType(type, typeof(TResponse)))!);
        return wrapper.Handle(request, serviceProvider, cancellationToken);
    }

    public IAsyncEnumerable<TResponse> CreateStream<TResponse>(IStreamRequest<TResponse> request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var wrapper = StreamWrappers<TResponse>.Cache.GetOrAdd(request.GetType(), static type =>
            (StreamWrapper<TResponse>)Activator.CreateInstance(typeof(StreamWrapper<,>).MakeGenericType(type, typeof(TResponse)))!);
        return wrapper.Handle(request, serviceProvider, cancellationToken);
    }

    public Task Publish<TNotification>(TNotification notification, CancellationToken cancellationToken = default)
        where TNotification : INotification
    {
        ArgumentNullException.ThrowIfNull(notification);
        // Keyed by the runtime type so publishing through a base type (e.g. INotification) still reaches the concrete handlers.
        var wrapper = NotificationWrapper.Cache.GetOrAdd(notification.GetType(), static type =>
            (NotificationWrapper)Activator.CreateInstance(typeof(NotificationWrapper<>).MakeGenericType(type))!);
        return wrapper.Handle(notification, serviceProvider, options.PublishStrategy, cancellationToken);
    }
}

internal static class RequestWrappers<TResponse>
{
    public static readonly ConcurrentDictionary<Type, RequestWrapper<TResponse>> Cache = new();
}

internal static class StreamWrappers<TResponse>
{
    public static readonly ConcurrentDictionary<Type, StreamWrapper<TResponse>> Cache = new();
}

internal abstract class RequestWrapper<TResponse>
{
    public abstract Task<TResponse> Handle(object request, IServiceProvider services, CancellationToken cancellationToken);
}

internal sealed class RequestWrapper<TRequest, TResponse> : RequestWrapper<TResponse>
    where TRequest : IRequest<TResponse>
{
    public override Task<TResponse> Handle(object request, IServiceProvider services, CancellationToken cancellationToken)
    {
        var typed = (TRequest)request;
        var handler = services.GetService<IRequestHandler<TRequest, TResponse>>()
            ?? throw new InvalidOperationException(
                $"No handler is registered for request type '{typeof(TRequest).FullName}'. " +
                $"Implement IRequestHandler<{typeof(TRequest).Name}, {typeof(TResponse).Name}> in an assembly passed to RegisterServicesFromAssembly.");

        // A behavior that calls next() without a token still propagates the caller's token.
        RequestHandlerDelegate<TResponse> next = ct => handler.Handle(typed, ct.CanBeCanceled ? ct : cancellationToken);

        var resolved = services.GetServices<IPipelineBehavior<TRequest, TResponse>>();
        var behaviors = resolved as IPipelineBehavior<TRequest, TResponse>[] ?? resolved.ToArray();
        for (var i = behaviors.Length - 1; i >= 0; i--)
        {
            var behavior = behaviors[i];
            var inner = next;
            next = ct => behavior.Handle(typed, inner, ct.CanBeCanceled ? ct : cancellationToken);
        }

        return next(cancellationToken);
    }
}

internal abstract class StreamWrapper<TResponse>
{
    public abstract IAsyncEnumerable<TResponse> Handle(object request, IServiceProvider services, CancellationToken cancellationToken);
}

internal sealed class StreamWrapper<TRequest, TResponse> : StreamWrapper<TResponse>
    where TRequest : IStreamRequest<TResponse>
{
    public override IAsyncEnumerable<TResponse> Handle(object request, IServiceProvider services, CancellationToken cancellationToken)
    {
        var handler = services.GetService<IStreamRequestHandler<TRequest, TResponse>>()
            ?? throw new InvalidOperationException(
                $"No stream handler is registered for request type '{typeof(TRequest).FullName}'. " +
                $"Implement IStreamRequestHandler<{typeof(TRequest).Name}, {typeof(TResponse).Name}> in an assembly passed to RegisterServicesFromAssembly.");
        return handler.Handle((TRequest)request, cancellationToken);
    }
}

internal abstract class NotificationWrapper
{
    public static readonly ConcurrentDictionary<Type, NotificationWrapper> Cache = new();

    public abstract Task Handle(object notification, IServiceProvider services, NotificationPublishStrategy strategy, CancellationToken cancellationToken);
}

internal sealed class NotificationWrapper<TNotification> : NotificationWrapper
    where TNotification : INotification
{
    public override async Task Handle(object notification, IServiceProvider services, NotificationPublishStrategy strategy, CancellationToken cancellationToken)
    {
        var typed = (TNotification)notification;
        var handlers = services.GetServices<INotificationHandler<TNotification>>();

        switch (strategy)
        {
            case NotificationPublishStrategy.Parallel:
                await Task.WhenAll(handlers.Select(h => Invoke(h, typed, cancellationToken))).ConfigureAwait(false);
                break;

            case NotificationPublishStrategy.SequentialAll:
                List<Exception>? errors = null;
                foreach (var handler in handlers)
                {
                    try
                    {
                        await handler.Handle(typed, cancellationToken).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        (errors ??= []).Add(ex);
                    }
                }

                if (errors is not null)
                {
                    throw new AggregateException($"{errors.Count} notification handler(s) for '{typeof(TNotification).FullName}' failed.", errors);
                }

                break;

            default:
                foreach (var handler in handlers)
                {
                    await handler.Handle(typed, cancellationToken).ConfigureAwait(false);
                }

                break;
        }
    }

    // Turns a handler that throws synchronously into a faulted task, so Task.WhenAll still starts every handler.
    private static Task Invoke(INotificationHandler<TNotification> handler, TNotification notification, CancellationToken cancellationToken)
    {
        try
        {
            return handler.Handle(notification, cancellationToken);
        }
        catch (Exception ex)
        {
            return Task.FromException(ex);
        }
    }
}
