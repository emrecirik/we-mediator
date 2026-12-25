using System.Runtime.CompilerServices;

namespace We.Mediator.Tests;

public sealed class Log
{
    private readonly List<string> _entries = [];

    public IReadOnlyList<string> Entries
    {
        get { lock (_entries) { return [.. _entries]; } }
    }

    public void Add(string entry)
    {
        lock (_entries) { _entries.Add(entry); }
    }
}

// ---- Requests ----

public sealed record Ping(string Message) : IRequest<string>;

public sealed class PingHandler(Log log) : IRequestHandler<Ping, string>
{
    public Task<string> Handle(Ping request, CancellationToken cancellationToken)
    {
        log.Add("handler");
        return Task.FromResult("Pong: " + request.Message);
    }
}

// Abstract, so scanning skips it; used to provoke a duplicate registration on purpose.
public abstract class SecondPingHandler : IRequestHandler<Ping, string>
{
    public abstract Task<string> Handle(Ping request, CancellationToken cancellationToken);
}

public sealed record VoidCommand(string Name) : IRequest;

public sealed class VoidCommandHandler(Log log) : RequestHandler<VoidCommand>
{
    public override Task Handle(VoidCommand request, CancellationToken cancellationToken)
    {
        log.Add("void:" + request.Name);
        return Task.CompletedTask;
    }
}

public sealed record UnitCommand : IRequest;

public sealed class UnitCommandHandler(Log log) : IRequestHandler<UnitCommand>
{
    public Task<Unit> Handle(UnitCommand request, CancellationToken cancellationToken)
    {
        log.Add("unit");
        return Task.FromResult(Unit.Value);
    }
}

public sealed record TokenProbe : IRequest<CancellationToken>;

public sealed class TokenProbeHandler : IRequestHandler<TokenProbe, CancellationToken>
{
    public Task<CancellationToken> Handle(TokenProbe request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(cancellationToken);
    }
}

public sealed record InstanceProbe : IRequest<Guid>;

public sealed class InstanceProbeHandler : IRequestHandler<InstanceProbe, Guid>
{
    private readonly Guid _id = Guid.NewGuid();

    public Task<Guid> Handle(InstanceProbe request, CancellationToken cancellationToken) => Task.FromResult(_id);
}

public sealed record Orphan : IRequest<int>;

public sealed record GenericRequest<T>(T Value) : IRequest<T>;

// Open generic: scanning must skip it rather than fail.
public sealed class GenericRequestHandler<T> : IRequestHandler<GenericRequest<T>, T>
    where T : struct
{
    public Task<T> Handle(GenericRequest<T> request, CancellationToken cancellationToken) => Task.FromResult(request.Value);
}

public interface IAudited
{
}

public sealed record AuditedPing : IRequest<string>, IAudited;

public sealed class AuditedPingHandler : IRequestHandler<AuditedPing, string>
{
    public Task<string> Handle(AuditedPing request, CancellationToken cancellationToken) => Task.FromResult("audited");
}

// ---- Behaviors ----

public sealed class OuterBehavior<TRequest, TResponse>(Log log) : IPipelineBehavior<TRequest, TResponse>
    where TRequest : notnull
{
    public async Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
    {
        log.Add("outer:before");
        var response = await next(cancellationToken);
        log.Add("outer:after");
        return response;
    }
}

// Calls next() without a token, the MediatR 12 style.
public sealed class InnerBehavior<TRequest, TResponse>(Log log) : IPipelineBehavior<TRequest, TResponse>
    where TRequest : notnull
{
    public async Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
    {
        log.Add("inner:before");
        var response = await next();
        log.Add("inner:after");
        return response;
    }
}

public sealed class PingOnlyBehavior(Log log) : IPipelineBehavior<Ping, string>
{
    public async Task<string> Handle(Ping request, RequestHandlerDelegate<string> next, CancellationToken cancellationToken)
    {
        log.Add("closed:before");
        var response = await next(cancellationToken);
        log.Add("closed:after");
        return response;
    }
}

public sealed class ShortCircuitBehavior : IPipelineBehavior<Ping, string>
{
    public Task<string> Handle(Ping request, RequestHandlerDelegate<string> next, CancellationToken cancellationToken) => Task.FromResult("cached");
}

public sealed class AuditBehavior<TRequest, TResponse>(Log log) : IPipelineBehavior<TRequest, TResponse>
    where TRequest : IAudited
{
    public Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
    {
        log.Add("audit:" + typeof(TRequest).Name);
        return next(cancellationToken);
    }
}

// ---- Notifications ----

public sealed record Note(string Text) : INotification;

public sealed class FirstNoteHandler(Log log) : INotificationHandler<Note>
{
    public Task Handle(Note notification, CancellationToken cancellationToken)
    {
        log.Add("first:" + notification.Text);
        return Task.CompletedTask;
    }
}

public sealed class SecondNoteHandler(Log log) : INotificationHandler<Note>
{
    public Task Handle(Note notification, CancellationToken cancellationToken)
    {
        log.Add("second:" + notification.Text);
        return Task.CompletedTask;
    }
}

public sealed record FailingNote : INotification;

public sealed class FailingNoteHandlerA : INotificationHandler<FailingNote>
{
    public Task Handle(FailingNote notification, CancellationToken cancellationToken) => throw new InvalidOperationException("A failed");
}

public sealed class FailingNoteHandlerB : INotificationHandler<FailingNote>
{
    public Task Handle(FailingNote notification, CancellationToken cancellationToken) => Task.FromException(new InvalidOperationException("B failed"));
}

public sealed class FailingNoteRecorder(Log log) : INotificationHandler<FailingNote>
{
    public Task Handle(FailingNote notification, CancellationToken cancellationToken)
    {
        log.Add("recorder");
        return Task.CompletedTask;
    }
}

public sealed record UnhandledNote : INotification;

// Two handlers that each wait for the other: completes only when they run concurrently.
public sealed record Rendezvous : INotification
{
    private int _arrived;

    public TaskCompletionSource AllArrived { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task Arrive()
    {
        if (Interlocked.Increment(ref _arrived) == 2)
        {
            AllArrived.SetResult();
        }

        return AllArrived.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }
}

public sealed class RendezvousHandlerA : INotificationHandler<Rendezvous>
{
    public Task Handle(Rendezvous notification, CancellationToken cancellationToken) => notification.Arrive();
}

public sealed class RendezvousHandlerB : INotificationHandler<Rendezvous>
{
    public Task Handle(Rendezvous notification, CancellationToken cancellationToken) => notification.Arrive();
}

// ---- Streams ----

public sealed record CountTo(int Max) : IStreamRequest<int>;

public sealed class CountToHandler : IStreamRequestHandler<CountTo, int>
{
    public async IAsyncEnumerable<int> Handle(CountTo request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        for (var i = 1; i <= request.Max; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Yield();
            yield return i;
        }
    }
}

public sealed record OrphanStream : IStreamRequest<int>;

// ---- Pre/post processors ----

public interface ITraced
{
    List<string> Trail { get; }
}

public sealed record TracedPing : IRequest<string>, ITraced
{
    public List<string> Trail { get; } = [];
}

public sealed class TracedPingHandler : IRequestHandler<TracedPing, string>
{
    public Task<string> Handle(TracedPing request, CancellationToken cancellationToken)
    {
        request.Trail.Add("handler");
        return Task.FromResult("traced");
    }
}

// Open generic and constrained: scanning registers it open, and it only runs for ITraced requests.
public sealed class TracePreProcessor<TRequest> : IRequestPreProcessor<TRequest>
    where TRequest : ITraced
{
    public Task Process(TRequest request, CancellationToken cancellationToken)
    {
        request.Trail.Add("pre");
        return Task.CompletedTask;
    }
}

public sealed class TracedPingPostProcessor : IRequestPostProcessor<TracedPing, string>
{
    public Task Process(TracedPing request, string response, CancellationToken cancellationToken)
    {
        request.Trail.Add("post:" + response);
        return Task.CompletedTask;
    }
}

// ---- Exception handlers and actions ----

public sealed record Explode(string Kind) : IRequest<string>;

public sealed class ExplodeHandler : IRequestHandler<Explode, string>
{
    // Throws synchronously on purpose: exception handlers must still see it.
    public Task<string> Handle(Explode request, CancellationToken cancellationToken) => request.Kind == "invalid"
        ? throw new InvalidOperationException("invalid")
        : Task.FromException<string>(new FormatException(request.Kind));
}

public sealed class ExplodeInvalidHandler(Log log) : IRequestExceptionHandler<Explode, string, InvalidOperationException>
{
    public Task Handle(Explode request, InvalidOperationException exception, RequestExceptionHandlerState<string> state, CancellationToken cancellationToken)
    {
        log.Add("handler:InvalidOperationException");
        state.SetHandled("recovered");
        return Task.CompletedTask;
    }
}

public sealed class ExplodeFallbackHandler(Log log) : IRequestExceptionHandler<Explode, string, Exception>
{
    public Task Handle(Explode request, Exception exception, RequestExceptionHandlerState<string> state, CancellationToken cancellationToken)
    {
        log.Add("handler:Exception");
        if (request.Kind == "fallback")
        {
            state.SetHandled("fallback");
        }

        return Task.CompletedTask;
    }
}

public sealed class ExplodeAction(Log log) : IRequestExceptionAction<Explode, Exception>
{
    public Task Execute(Explode request, Exception exception, CancellationToken cancellationToken)
    {
        log.Add("action:" + exception.GetType().Name);
        return Task.CompletedTask;
    }
}

// ---- Stream behaviors ----

public sealed class StreamLogBehavior<TRequest, TResponse>(Log log) : IStreamPipelineBehavior<TRequest, TResponse>
    where TRequest : notnull
{
    public IAsyncEnumerable<TResponse> Handle(TRequest request, StreamHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
    {
        log.Add("stream:" + typeof(TRequest).Name);
        return next();
    }
}

public sealed class TimesTenStreamBehavior : IStreamPipelineBehavior<CountTo, int>
{
    public async IAsyncEnumerable<int> Handle(CountTo request, StreamHandlerDelegate<int> next, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (var item in next(cancellationToken).WithCancellation(cancellationToken))
        {
            yield return item * 10;
        }
    }
}

// ---- Notification publisher ----

public sealed class ReversePublisher(Log log) : INotificationPublisher
{
    public async Task Publish(IEnumerable<NotificationHandlerExecutor> handlerExecutors, INotification notification, CancellationToken cancellationToken)
    {
        log.Add("publisher");
        foreach (var executor in handlerExecutors.Reverse())
        {
            await executor.HandlerCallback(notification, cancellationToken);
        }
    }
}
