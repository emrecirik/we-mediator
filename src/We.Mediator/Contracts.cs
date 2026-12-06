namespace We.Mediator;

/// <summary>
/// Represents a void result. Returned by requests that produce no value.
/// </summary>
public readonly record struct Unit
{
    /// <summary>The single value of <see cref="Unit"/>.</summary>
    public static readonly Unit Value;
}

/// <summary>Marker interface for every request, regardless of its response type.</summary>
public interface IBaseRequest
{
}

/// <summary>A request that is handled by exactly one handler and returns a <typeparamref name="TResponse"/>.</summary>
/// <typeparam name="TResponse">The response type.</typeparam>
public interface IRequest<out TResponse> : IBaseRequest
{
}

/// <summary>A request that returns no value (<see cref="Unit"/>).</summary>
public interface IRequest : IRequest<Unit>
{
}

/// <summary>Handles a request of type <typeparamref name="TRequest"/>.</summary>
/// <typeparam name="TRequest">The request type.</typeparam>
/// <typeparam name="TResponse">The response type.</typeparam>
public interface IRequestHandler<in TRequest, TResponse>
    where TRequest : IRequest<TResponse>
{
    /// <summary>Handles the request.</summary>
    /// <param name="request">The request.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The response.</returns>
    Task<TResponse> Handle(TRequest request, CancellationToken cancellationToken);
}

/// <summary>Handles a request that returns no value. See <see cref="RequestHandler{TRequest}"/> for a base class that lets you return a plain <see cref="Task"/>.</summary>
/// <typeparam name="TRequest">The request type.</typeparam>
public interface IRequestHandler<in TRequest> : IRequestHandler<TRequest, Unit>
    where TRequest : IRequest
{
}

/// <summary>
/// Base class for handlers of requests that return no value: implement
/// <see cref="Handle(TRequest, CancellationToken)"/> returning a plain <see cref="Task"/>.
/// </summary>
/// <typeparam name="TRequest">The request type.</typeparam>
public abstract class RequestHandler<TRequest> : IRequestHandler<TRequest>
    where TRequest : IRequest
{
    /// <summary>Handles the request.</summary>
    /// <param name="request">The request.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when the request has been handled.</returns>
    public abstract Task Handle(TRequest request, CancellationToken cancellationToken);

    async Task<Unit> IRequestHandler<TRequest, Unit>.Handle(TRequest request, CancellationToken cancellationToken)
    {
        await Handle(request, cancellationToken).ConfigureAwait(false);
        return Unit.Value;
    }
}

/// <summary>Invokes the next step of the pipeline: the next behavior, or the handler itself.</summary>
/// <typeparam name="TResponse">The response type.</typeparam>
/// <param name="cancellationToken">
/// Cancellation token. When omitted (or not cancelable), the token passed to
/// <see cref="ISender.Send{TResponse}(IRequest{TResponse}, CancellationToken)"/> is used.
/// </param>
/// <returns>The response.</returns>
public delegate Task<TResponse> RequestHandlerDelegate<TResponse>(CancellationToken cancellationToken = default);

/// <summary>
/// Wraps the handling of a request. Behaviors run in registration order: the first registered is the outermost.
/// </summary>
/// <typeparam name="TRequest">The request type.</typeparam>
/// <typeparam name="TResponse">The response type.</typeparam>
public interface IPipelineBehavior<in TRequest, TResponse>
    where TRequest : notnull
{
    /// <summary>Runs the behavior. Call <paramref name="next"/> to continue, or return without calling it to short-circuit.</summary>
    /// <param name="request">The request.</param>
    /// <param name="next">The next step of the pipeline.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The response.</returns>
    Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken);
}

/// <summary>Marker interface for notifications, which are delivered to zero or more handlers.</summary>
public interface INotification
{
}

/// <summary>Handles a notification of type <typeparamref name="TNotification"/>.</summary>
/// <typeparam name="TNotification">The notification type.</typeparam>
public interface INotificationHandler<in TNotification>
    where TNotification : INotification
{
    /// <summary>Handles the notification.</summary>
    /// <param name="notification">The notification.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when the notification has been handled.</returns>
    Task Handle(TNotification notification, CancellationToken cancellationToken);
}

/// <summary>A request whose response is a stream of <typeparamref name="TResponse"/> items.</summary>
/// <typeparam name="TResponse">The item type.</typeparam>
public interface IStreamRequest<out TResponse>
{
}

/// <summary>Handles a stream request of type <typeparamref name="TRequest"/>.</summary>
/// <typeparam name="TRequest">The stream request type.</typeparam>
/// <typeparam name="TResponse">The item type.</typeparam>
public interface IStreamRequestHandler<in TRequest, out TResponse>
    where TRequest : IStreamRequest<TResponse>
{
    /// <summary>Produces the stream.</summary>
    /// <param name="request">The request.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The stream of items.</returns>
    IAsyncEnumerable<TResponse> Handle(TRequest request, CancellationToken cancellationToken);
}

/// <summary>Sends requests and stream requests to their single handler.</summary>
public interface ISender
{
    /// <summary>Sends a request through the pipeline to its handler.</summary>
    /// <typeparam name="TResponse">The response type.</typeparam>
    /// <param name="request">The request.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The handler's response.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="request"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">No handler is registered for the request type.</exception>
    Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default);

    /// <summary>Creates the stream for a stream request.</summary>
    /// <typeparam name="TResponse">The item type.</typeparam>
    /// <param name="request">The stream request.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The handler's stream.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="request"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">No handler is registered for the request type.</exception>
    IAsyncEnumerable<TResponse> CreateStream<TResponse>(IStreamRequest<TResponse> request, CancellationToken cancellationToken = default);
}

/// <summary>Publishes notifications to all of their handlers.</summary>
public interface IPublisher
{
    /// <summary>
    /// Publishes a notification to every handler registered for its runtime type, using the configured
    /// <see cref="NotificationPublishStrategy"/>. Completes immediately when there are no handlers.
    /// </summary>
    /// <typeparam name="TNotification">The notification type.</typeparam>
    /// <param name="notification">The notification.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when the handlers have run.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="notification"/> is <see langword="null"/>.</exception>
    Task Publish<TNotification>(TNotification notification, CancellationToken cancellationToken = default)
        where TNotification : INotification;
}

/// <summary>Sends requests and publishes notifications.</summary>
public interface IMediator : ISender, IPublisher
{
}

/// <summary>How <see cref="IPublisher.Publish{TNotification}(TNotification, CancellationToken)"/> runs the handlers.</summary>
public enum NotificationPublishStrategy
{
    /// <summary>One after another, in registration order; stops at the first exception, which propagates unchanged.</summary>
    Sequential,

    /// <summary>One after another, in registration order; runs all of them, then throws an <see cref="AggregateException"/> if any failed.</summary>
    SequentialAll,

    /// <summary>All at once with <see cref="Task.WhenAll(IEnumerable{Task})"/>; the first exception propagates.</summary>
    Parallel,
}
