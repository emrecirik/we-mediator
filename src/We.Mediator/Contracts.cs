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

/// <summary>Invokes the next step of a stream pipeline: the next stream behavior, or the stream handler itself.</summary>
/// <typeparam name="TResponse">The item type.</typeparam>
/// <param name="cancellationToken">
/// Cancellation token. When omitted (or not cancelable), the token passed to
/// <see cref="ISender.CreateStream{TResponse}(IStreamRequest{TResponse}, CancellationToken)"/> is used.
/// </param>
/// <returns>The stream of items.</returns>
public delegate IAsyncEnumerable<TResponse> StreamHandlerDelegate<TResponse>(CancellationToken cancellationToken = default);

/// <summary>
/// Wraps the creation of a stream. Stream behaviors run in registration order: the first registered is the outermost.
/// </summary>
/// <typeparam name="TRequest">The stream request type.</typeparam>
/// <typeparam name="TResponse">The item type.</typeparam>
public interface IStreamPipelineBehavior<in TRequest, TResponse>
    where TRequest : notnull
{
    /// <summary>Runs the behavior. Return <paramref name="next"/>'s stream (or a stream that wraps it), or another stream to short-circuit.</summary>
    /// <param name="request">The stream request.</param>
    /// <param name="next">The next step of the stream pipeline.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The stream of items.</returns>
    IAsyncEnumerable<TResponse> Handle(TRequest request, StreamHandlerDelegate<TResponse> next, CancellationToken cancellationToken);
}

/// <summary>Runs before the handler of a <typeparamref name="TRequest"/>, inside the pipeline behaviors. Found by assembly scanning.</summary>
/// <typeparam name="TRequest">The request type.</typeparam>
public interface IRequestPreProcessor<in TRequest>
    where TRequest : notnull
{
    /// <summary>Processes the request before its handler runs.</summary>
    /// <param name="request">The request.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when processing is done.</returns>
    Task Process(TRequest request, CancellationToken cancellationToken);
}

/// <summary>Runs after the handler of a <typeparamref name="TRequest"/> succeeds, inside the pipeline behaviors. Found by assembly scanning.</summary>
/// <typeparam name="TRequest">The request type.</typeparam>
/// <typeparam name="TResponse">The response type.</typeparam>
public interface IRequestPostProcessor<in TRequest, in TResponse>
    where TRequest : notnull
{
    /// <summary>Processes the request and its response after the handler has run.</summary>
    /// <param name="request">The request.</param>
    /// <param name="response">The handler's response.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when processing is done.</returns>
    Task Process(TRequest request, TResponse response, CancellationToken cancellationToken);
}

/// <summary>Carries the outcome of an <see cref="IRequestExceptionHandler{TRequest, TResponse, TException}"/>.</summary>
/// <typeparam name="TResponse">The response type.</typeparam>
public sealed class RequestExceptionHandlerState<TResponse>
{
    /// <summary>Whether a handler has handled the exception. When <see langword="true"/>, <see cref="Response"/> is returned instead of throwing.</summary>
    public bool Handled { get; private set; }

    /// <summary>The response returned to the caller when <see cref="Handled"/> is <see langword="true"/>.</summary>
    public TResponse? Response { get; private set; }

    /// <summary>Marks the exception as handled and sets the response returned to the caller.</summary>
    /// <param name="response">The response.</param>
    public void SetHandled(TResponse response)
    {
        Handled = true;
        Response = response;
    }
}

/// <summary>
/// Handles a <typeparamref name="TException"/> thrown while sending a <typeparamref name="TRequest"/>: call
/// <see cref="RequestExceptionHandlerState{TResponse}.SetHandled(TResponse)"/> to return a response instead of throwing.
/// Handlers for the most derived exception type run first. Found by assembly scanning.
/// </summary>
/// <typeparam name="TRequest">The request type.</typeparam>
/// <typeparam name="TResponse">The response type.</typeparam>
/// <typeparam name="TException">The exception type, or a base type of it.</typeparam>
public interface IRequestExceptionHandler<in TRequest, TResponse, in TException>
    where TRequest : notnull
    where TException : Exception
{
    /// <summary>Handles the exception.</summary>
    /// <param name="request">The request.</param>
    /// <param name="exception">The exception.</param>
    /// <param name="state">Call <see cref="RequestExceptionHandlerState{TResponse}.SetHandled(TResponse)"/> on it to recover.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when the exception has been handled.</returns>
    Task Handle(TRequest request, TException exception, RequestExceptionHandlerState<TResponse> state, CancellationToken cancellationToken);
}

/// <summary>
/// Runs for a <typeparamref name="TException"/> thrown while sending a <typeparamref name="TRequest"/> that no
/// <see cref="IRequestExceptionHandler{TRequest, TResponse, TException}"/> handled (for logging, alerts); the exception
/// is then rethrown. Found by assembly scanning.
/// </summary>
/// <typeparam name="TRequest">The request type.</typeparam>
/// <typeparam name="TException">The exception type, or a base type of it.</typeparam>
public interface IRequestExceptionAction<in TRequest, in TException>
    where TRequest : notnull
    where TException : Exception
{
    /// <summary>Runs the action.</summary>
    /// <param name="request">The request.</param>
    /// <param name="exception">The exception.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when the action has run.</returns>
    Task Execute(TRequest request, TException exception, CancellationToken cancellationToken);
}

/// <summary>One notification handler and the callback that invokes it, passed to an <see cref="INotificationPublisher"/>.</summary>
/// <param name="HandlerInstance">The handler instance.</param>
/// <param name="HandlerCallback">Invokes the handler with a notification and a cancellation token.</param>
public sealed record NotificationHandlerExecutor(object HandlerInstance, Func<INotification, CancellationToken, Task> HandlerCallback);

/// <summary>
/// Delivers a notification to its handlers, replacing <see cref="NotificationPublishStrategy"/>. Register one with
/// <see cref="WeMediatorOptions.UseNotificationPublisher{TPublisher}"/>.
/// </summary>
public interface INotificationPublisher
{
    /// <summary>Invokes the handlers.</summary>
    /// <param name="handlerExecutors">The handlers, in registration order.</param>
    /// <param name="notification">The notification.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when the handlers have run.</returns>
    Task Publish(IEnumerable<NotificationHandlerExecutor> handlerExecutors, INotification notification, CancellationToken cancellationToken);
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

    /// <summary>Sends a request whose type is known only at run time (for example, deserialized from a queue).</summary>
    /// <param name="request">An object that implements <see cref="IRequest{TResponse}"/>.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The handler's response, boxed; <see cref="Unit.Value"/> for a void request.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="request"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="request"/> does not implement <see cref="IRequest{TResponse}"/>.</exception>
    /// <exception cref="InvalidOperationException">No handler is registered for the request type.</exception>
    Task<object?> Send(object request, CancellationToken cancellationToken = default) => ObjectDispatch.Send(this, request, cancellationToken);

    /// <summary>Creates the stream for a stream request whose type is known only at run time.</summary>
    /// <param name="request">An object that implements <see cref="IStreamRequest{TResponse}"/>.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The handler's stream, with boxed items.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="request"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="request"/> does not implement <see cref="IStreamRequest{TResponse}"/>.</exception>
    /// <exception cref="InvalidOperationException">No handler is registered for the request type.</exception>
    IAsyncEnumerable<object?> CreateStream(object request, CancellationToken cancellationToken = default) => ObjectDispatch.CreateStream(this, request, cancellationToken);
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

    /// <summary>Publishes a notification whose type is known only at run time.</summary>
    /// <param name="notification">An object that implements <see cref="INotification"/>.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when the handlers have run.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="notification"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="notification"/> does not implement <see cref="INotification"/>.</exception>
    Task Publish(object notification, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(notification);
        return notification is INotification typed
            ? Publish(typed, cancellationToken)
            : throw new ArgumentException($"'{notification.GetType().FullName}' does not implement INotification.", nameof(notification));
    }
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
