using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.DependencyInjection;

namespace We.Mediator;

internal sealed class Mediator(IServiceProvider serviceProvider, WeMediatorOptions options) : IMediator
{
    public Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var wrapper = RequestWrappers<TResponse>.Cache.GetOrAdd(request.GetType(), static type =>
            (RequestWrapper<TResponse>)Activator.CreateInstance(typeof(RequestWrapper<,>).MakeGenericType(type, typeof(TResponse)))!);
        return Telemetry.Enabled
            ? SendTraced(wrapper, request, cancellationToken)
            : wrapper.Handle(request, serviceProvider, cancellationToken);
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
        return Telemetry.Enabled
            ? PublishTraced(wrapper, notification, cancellationToken)
            : wrapper.Handle(notification, serviceProvider, options.PublishStrategy, cancellationToken);
    }

    // Kept out of Send/Publish so the untraced path allocates nothing extra.
    private async Task<TResponse> SendTraced<TResponse>(RequestWrapper<TResponse> wrapper, object request, CancellationToken cancellationToken)
    {
        using var telemetry = new Telemetry("send", request.GetType());
        try
        {
            return await wrapper.Handle(request, serviceProvider, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            telemetry.Fail(ex);
            throw;
        }
    }

    private async Task PublishTraced(NotificationWrapper wrapper, object notification, CancellationToken cancellationToken)
    {
        using var telemetry = new Telemetry("publish", notification.GetType());
        try
        {
            await wrapper.Handle(notification, serviceProvider, options.PublishStrategy, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            telemetry.Fail(ex);
            throw;
        }
    }
}

// Backs the ISender overloads that take an object: one cached delegate per runtime request type.
internal static class ObjectDispatch
{
    private static readonly ConcurrentDictionary<Type, Func<ISender, object, CancellationToken, Task<object?>>> Requests = new();
    private static readonly ConcurrentDictionary<Type, Func<ISender, object, CancellationToken, IAsyncEnumerable<object?>>> Streams = new();

    public static Task<object?> Send(ISender sender, object request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Requests.GetOrAdd(request.GetType(), static type =>
            Create<Func<ISender, object, CancellationToken, Task<object?>>>(type, typeof(IRequest<>), nameof(SendTyped)))(sender, request, cancellationToken);
    }

    public static IAsyncEnumerable<object?> CreateStream(ISender sender, object request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Streams.GetOrAdd(request.GetType(), static type =>
            Create<Func<ISender, object, CancellationToken, IAsyncEnumerable<object?>>>(type, typeof(IStreamRequest<>), nameof(StreamTyped)))(sender, request, cancellationToken);
    }

    private static TDelegate Create<TDelegate>(Type requestType, Type requestDefinition, string method)
        where TDelegate : Delegate
    {
        var iface = requestType.GetInterfaces().FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == requestDefinition)
            ?? throw new ArgumentException($"'{requestType.FullName}' does not implement {requestDefinition.Name.Split('`')[0]}<TResponse>.", "request");
        return typeof(ObjectDispatch).GetMethod(method, BindingFlags.NonPublic | BindingFlags.Static)!
            .MakeGenericMethod(iface.GetGenericArguments()[0])
            .CreateDelegate<TDelegate>();
    }

    private static async Task<object?> SendTyped<TResponse>(ISender sender, object request, CancellationToken cancellationToken) =>
        await sender.Send((IRequest<TResponse>)request, cancellationToken).ConfigureAwait(false);

    // CreateStream runs eagerly so a missing handler throws here, as with the generic overload.
    private static IAsyncEnumerable<object?> StreamTyped<TResponse>(ISender sender, object request, CancellationToken cancellationToken) =>
        Box(sender.CreateStream((IStreamRequest<TResponse>)request, cancellationToken));

    private static async IAsyncEnumerable<object?> Box<TResponse>(IAsyncEnumerable<TResponse> source, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await foreach (var item in source.WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            yield return item;
        }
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

        var preProcessors = ToArray(services.GetServices<IRequestPreProcessor<TRequest>>());
        var postProcessors = ToArray(services.GetServices<IRequestPostProcessor<TRequest, TResponse>>());
        if (preProcessors.Length > 0 || postProcessors.Length > 0)
        {
            var core = next;
            next = ct => Process(typed, core, preProcessors, postProcessors, ct.CanBeCanceled ? ct : cancellationToken);
        }

        var behaviors = ToArray(services.GetServices<IPipelineBehavior<TRequest, TResponse>>());
        for (var i = behaviors.Length - 1; i >= 0; i--)
        {
            var behavior = behaviors[i];
            var inner = next;
            next = ct => behavior.Handle(typed, inner, ct.CanBeCanceled ? ct : cancellationToken);
        }

        Task<TResponse> task;
        try
        {
            task = next(cancellationToken);
        }
        catch (Exception ex)
        {
            task = Task.FromException<TResponse>(ex);
        }

        return task.IsCompletedSuccessfully ? task : HandleExceptions(task, typed, services, cancellationToken);
    }

    private static T[] ToArray<T>(IEnumerable<T> services) => services as T[] ?? services.ToArray();

    private static async Task<TResponse> Process(
        TRequest request,
        RequestHandlerDelegate<TResponse> handler,
        IRequestPreProcessor<TRequest>[] preProcessors,
        IRequestPostProcessor<TRequest, TResponse>[] postProcessors,
        CancellationToken cancellationToken)
    {
        foreach (var processor in preProcessors)
        {
            await processor.Process(request, cancellationToken).ConfigureAwait(false);
        }

        var response = await handler(cancellationToken).ConfigureAwait(false);
        foreach (var processor in postProcessors)
        {
            await processor.Process(request, response, cancellationToken).ConfigureAwait(false);
        }

        return response;
    }

    // Exception handlers run from the most derived exception type up to Exception; if none handles it, the actions run and it is rethrown.
    private static async Task<TResponse> HandleExceptions(Task<TResponse> task, TRequest request, IServiceProvider services, CancellationToken cancellationToken)
    {
        try
        {
            return await task.ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            var dispatchers = new List<ExceptionDispatcher<TRequest, TResponse>>();
            for (var type = ex.GetType(); type != typeof(object); type = type.BaseType!)
            {
                dispatchers.Add(ExceptionDispatcher<TRequest, TResponse>.For(type));
            }

            var state = new RequestExceptionHandlerState<TResponse>();
            foreach (var dispatcher in dispatchers)
            {
                if (await dispatcher.Handle(request, ex, state, services, cancellationToken).ConfigureAwait(false))
                {
                    return state.Response!;
                }
            }

            foreach (var dispatcher in dispatchers)
            {
                await dispatcher.Act(request, ex, services, cancellationToken).ConfigureAwait(false);
            }

            throw;
        }
    }
}

internal abstract class ExceptionDispatcher<TRequest, TResponse>
    where TRequest : notnull
{
    private static readonly ConcurrentDictionary<Type, ExceptionDispatcher<TRequest, TResponse>> Cache = new();

    public static ExceptionDispatcher<TRequest, TResponse> For(Type exceptionType) => Cache.GetOrAdd(exceptionType, static type =>
        (ExceptionDispatcher<TRequest, TResponse>)Activator.CreateInstance(typeof(ExceptionDispatcher<,,>).MakeGenericType(typeof(TRequest), typeof(TResponse), type))!);

    // Returns true when a handler marked the exception as handled.
    public abstract Task<bool> Handle(TRequest request, Exception exception, RequestExceptionHandlerState<TResponse> state, IServiceProvider services, CancellationToken cancellationToken);

    public abstract Task Act(TRequest request, Exception exception, IServiceProvider services, CancellationToken cancellationToken);
}

internal sealed class ExceptionDispatcher<TRequest, TResponse, TException> : ExceptionDispatcher<TRequest, TResponse>
    where TRequest : notnull
    where TException : Exception
{
    public override async Task<bool> Handle(TRequest request, Exception exception, RequestExceptionHandlerState<TResponse> state, IServiceProvider services, CancellationToken cancellationToken)
    {
        foreach (var handler in services.GetServices<IRequestExceptionHandler<TRequest, TResponse, TException>>())
        {
            await handler.Handle(request, (TException)exception, state, cancellationToken).ConfigureAwait(false);
            if (state.Handled)
            {
                return true;
            }
        }

        return false;
    }

    public override async Task Act(TRequest request, Exception exception, IServiceProvider services, CancellationToken cancellationToken)
    {
        foreach (var action in services.GetServices<IRequestExceptionAction<TRequest, TException>>())
        {
            await action.Execute(request, (TException)exception, cancellationToken).ConfigureAwait(false);
        }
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

        var typed = (TRequest)request;
        StreamHandlerDelegate<TResponse> next = ct => handler.Handle(typed, ct.CanBeCanceled ? ct : cancellationToken);

        var resolved = services.GetServices<IStreamPipelineBehavior<TRequest, TResponse>>();
        var behaviors = resolved as IStreamPipelineBehavior<TRequest, TResponse>[] ?? resolved.ToArray();
        for (var i = behaviors.Length - 1; i >= 0; i--)
        {
            var behavior = behaviors[i];
            var inner = next;
            next = ct => behavior.Handle(typed, inner, ct.CanBeCanceled ? ct : cancellationToken);
        }

        return next(cancellationToken);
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

        var publisher = services.GetService<INotificationPublisher>();
        if (publisher is not null)
        {
            var executors = handlers.Select(h => new NotificationHandlerExecutor(h, (n, ct) => h.Handle((TNotification)n, ct))).ToArray();
            await publisher.Publish(executors, typed, cancellationToken).ConfigureAwait(false);
            return;
        }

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
