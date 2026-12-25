# We.Mediator

[![NuGet](https://img.shields.io/nuget/v/WeMediator.svg)](https://www.nuget.org/packages/WeMediator)
[![NuGet downloads](https://img.shields.io/nuget/dt/WeMediator.svg)](https://www.nuget.org/packages/WeMediator)
[![CI](https://github.com/emrecirik/we-mediator/actions/workflows/ci.yml/badge.svg)](https://github.com/emrecirik/we-mediator/actions/workflows/ci.yml)
[![MIT License](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)
[![.NET 8 | 10](https://img.shields.io/badge/.NET-8%20%7C%2010-512bd4.svg)](https://dotnet.microsoft.com)

[Türkçe](README.tr.md)

Free, open-source mediator for .NET — MIT. A drop-in-style alternative to MediatR.

## Features

- Requests with one handler (`IRequest<TResponse>`), and void requests (`IRequest` → `Unit`), with a
  `RequestHandler<TRequest>` base class so a void handler can return a plain `Task`
- Pipeline behaviors (`IPipelineBehavior<TRequest, TResponse>`), open generic or closed, run in
  registration order — the first registered is the outermost; generic constraints are honoured, so
  `where TRequest : IAudited` only wraps the requests that implement it
- Notifications with any number of handlers, three publish strategies: `Sequential` (stop at the
  first failure), `SequentialAll` (run all, then throw `AggregateException`) and `Parallel`
  (`Task.WhenAll`)
- Stream requests (`IStreamRequest<T>` → `IAsyncEnumerable<T>`) with their own stream behaviors
  (`IStreamPipelineBehavior<TRequest, T>`)
- Request pre/post processors, and exception handlers that can recover with a response
  (`IRequestExceptionHandler`) or just observe (`IRequestExceptionAction`) — the MediatR model
- `Send(object)`, `CreateStream(object)` and `Publish(object)` for messages whose type is known only
  at run time; a custom `INotificationPublisher` when the three strategies are not enough
- **Built-in OpenTelemetry**: an activity and a duration histogram for every `Send` and `Publish`,
  with no extra package and no cost when nobody listens
- Assembly scanning that registers handlers, processors and exception handlers; two handlers for the
  same request fail **at registration**, not at the first call — and `ValidateHandlers` also fails
  at registration for every request that has **no** handler
- `CancellationToken` everywhere — a behavior that calls `next()` without a token still passes the
  caller's token to the handler
- One dependency: `Microsoft.Extensions.DependencyInjection.Abstractions`. No `dynamic`; reflection
  only once per request type, then a cached wrapper
- `net8.0` and `net10.0`, nullable annotated, SourceLink

## Install

```bash
dotnet add package WeMediator
```

## Quick start

```csharp
using Microsoft.Extensions.DependencyInjection;
using We.Mediator;

var services = new ServiceCollection();
services.AddWeMediator(options =>
{
    options.RegisterServicesFromAssemblyContaining<Program>();
});

using var provider = services.BuildServiceProvider();
var mediator = provider.GetRequiredService<IMediator>();

var greeting = await mediator.Send(new Greet("World"));
Console.WriteLine(greeting);

await mediator.Send(new CreateOrder(42));

// A request with a response.
public sealed record Greet(string Name) : IRequest<string>;

public sealed class GreetHandler : IRequestHandler<Greet, string>
{
    public Task<string> Handle(Greet request, CancellationToken cancellationToken)
        => Task.FromResult($"Hello, {request.Name}!");
}

// A request without a response.
public sealed record CreateOrder(int Id) : IRequest;

public sealed class CreateOrderHandler : RequestHandler<CreateOrder>
{
    public override Task Handle(CreateOrder request, CancellationToken cancellationToken)
    {
        Console.WriteLine($"Order {request.Id} created");
        return Task.CompletedTask;
    }
}
```

The full program, with notifications and streams, is in [samples/We.Mediator.Sample](samples/We.Mediator.Sample/Program.cs).

Inject `IMediator`, or the narrower `ISender` / `IPublisher`, wherever you need them.

## Pipeline behaviors

```csharp
public sealed class LoggingBehavior<TRequest, TResponse> : IPipelineBehavior<TRequest, TResponse>
    where TRequest : notnull
{
    public async Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
    {
        Console.WriteLine($"-> {typeof(TRequest).Name}");
        var response = await next(cancellationToken);
        Console.WriteLine($"<- {typeof(TRequest).Name}");
        return response;
    }
}
```

```csharp
services.AddWeMediator(options =>
{
    options.RegisterServicesFromAssemblyContaining<Program>();
    options.AddOpenBehavior(typeof(LoggingBehavior<,>));       // outermost
    options.AddOpenBehavior(typeof(ValidationBehavior<,>));
    options.AddBehavior<CreateOrder, Unit, OrderAuditBehavior>(); // innermost, CreateOrder only
});
```

A behavior short-circuits the pipeline by returning without calling `next` (a cache hit, a failed
validation). Behaviors are not discovered by scanning — you list them, so their order is explicit.

## Notifications

```csharp
public sealed record OrderCreated(int Id) : INotification;

public sealed class SendEmail : INotificationHandler<OrderCreated>
{
    public Task Handle(OrderCreated notification, CancellationToken cancellationToken) => /* ... */ Task.CompletedTask;
}

await mediator.Publish(new OrderCreated(42));
```

| `PublishStrategy` | Behavior |
| --- | --- |
| `Sequential` (default) | One handler after another; the first exception stops the rest and propagates unchanged. |
| `SequentialAll` | One after another; every handler runs, then an `AggregateException` with every failure is thrown. |
| `Parallel` | All handlers start at once (`Task.WhenAll`); the first exception propagates. |

```csharp
services.AddWeMediator(o =>
{
    o.RegisterServicesFromAssemblyContaining<Program>();
    o.PublishStrategy = NotificationPublishStrategy.SequentialAll;
});
```

Handlers are found by the notification's runtime type, so publishing a value typed as
`INotification` still reaches its concrete handlers. Publishing with no handlers is a no-op.

## Streams

```csharp
public sealed record Countdown(int From) : IStreamRequest<int>;

public sealed class CountdownHandler : IStreamRequestHandler<Countdown, int>
{
    public async IAsyncEnumerable<int> Handle(Countdown request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        for (var i = request.From; i > 0; i--)
        {
            await Task.Delay(10, cancellationToken);
            yield return i;
        }
    }
}

await foreach (var n in mediator.CreateStream(new Countdown(3)))
{
    Console.WriteLine(n);
}
```

Stream behaviors wrap a stream the way pipeline behaviors wrap a request, and are listed the same
way: `o.AddOpenStreamBehavior(typeof(X<,>))` or `o.AddStreamBehavior<Countdown, int, X>()`.

## Processors and exception handlers

Found by assembly scanning, like handlers. An open generic one such as `AuditPreProcessor<TRequest>`
is registered too, and its constraints decide which requests it runs for.

```csharp
public sealed class AuditPreProcessor<TRequest> : IRequestPreProcessor<TRequest>
    where TRequest : IAudited
{
    public Task Process(TRequest request, CancellationToken cancellationToken) => /* ... */ Task.CompletedTask;
}

public sealed class NotFoundToNull : IRequestExceptionHandler<GetOrder, Order?, KeyNotFoundException>
{
    public Task Handle(GetOrder request, KeyNotFoundException exception, RequestExceptionHandlerState<Order?> state, CancellationToken cancellationToken)
    {
        state.SetHandled(null); // Send returns null instead of throwing
        return Task.CompletedTask;
    }
}
```

- Pre-processors run just before the handler and post-processors just after it succeeds, both inside
  the pipeline behaviors.
- When `Send` throws, exception handlers run from the most derived exception type up to `Exception`;
  the first that calls `SetHandled` wins. If none does, every `IRequestExceptionAction` for the
  exception runs and the original exception is rethrown unchanged.

## Runtime-typed messages and custom publishers

```csharp
object message = JsonSerializer.Deserialize(json, type)!;
object? response = await mediator.Send(message); // or Publish(message), CreateStream(message)
```

```csharp
public sealed class LoggingPublisher(ILogger<LoggingPublisher> logger) : INotificationPublisher
{
    public async Task Publish(IEnumerable<NotificationHandlerExecutor> handlers, INotification notification, CancellationToken cancellationToken)
    {
        foreach (var handler in handlers)
        {
            logger.LogInformation("{Handler}", handler.HandlerInstance.GetType().Name);
            await handler.HandlerCallback(notification, cancellationToken);
        }
    }
}

services.AddWeMediator(o => o.RegisterServicesFromAssemblyContaining<Program>().UseNotificationPublisher<LoggingPublisher>());
```

## OpenTelemetry

Every `Send` and `Publish` starts an activity (`Send CreateOrder`, `Publish OrderCreated`) and records
its duration in the `we_mediator.request.duration` histogram (seconds), tagged with the operation, the
request type and, on failure, `error.type`. Turn them on with the names in `WeMediatorDiagnostics`:

```csharp
builder.Services.AddOpenTelemetry()
    .WithTracing(t => t.AddSource(WeMediatorDiagnostics.ActivitySourceName))
    .WithMetrics(m => m.AddMeter(WeMediatorDiagnostics.MeterName));
```

## Startup validation

```csharp
services.AddWeMediator(o =>
{
    o.RegisterServicesFromAssemblyContaining<Program>();
    o.ValidateHandlers = true; // throws here, listing every request and stream request without a handler
});
```

Handlers you register by hand must be added before `AddWeMediator`.

## Migrating from MediatR

Most handler code compiles unchanged after swapping namespaces. The differences:

| | MediatR 12.x | We.Mediator |
| --- | --- | --- |
| Package | `MediatR` | `We.Mediator` |
| Namespace | `using MediatR;` | `using We.Mediator;` |
| Registration | `services.AddMediatR(cfg => ...)` | `services.AddWeMediator(o => ...)` |
| Options class | `MediatRServiceConfiguration` | `WeMediatorOptions` |
| Scan an assembly | `cfg.RegisterServicesFromAssembly(...)` | same name |
| Open behavior | `cfg.AddOpenBehavior(typeof(X<,>))` | same name |
| Closed behavior | `cfg.AddBehavior<IPipelineBehavior<Req, Res>, X>()` | `o.AddBehavior<Req, Res, X>()` |
| Void request | `IRequest` (no `Unit`) | `IRequest` is `IRequest<Unit>`; `Send` returns `Task<Unit>` |
| Void handler | `IRequestHandler<T>` with `Task Handle(...)` | derive from `RequestHandler<T>` and `override Task Handle(...)`, or implement `IRequestHandler<T>` returning `Task<Unit>` |
| Publish strategy | `cfg.NotificationPublisher = new TaskWhenAllPublisher()` | `o.PublishStrategy = NotificationPublishStrategy.Parallel` |
| Custom publisher | `cfg.NotificationPublisherType = typeof(X)` | `o.UseNotificationPublisher<X>()` |
| Stream behavior | `cfg.AddOpenStreamBehavior(...)`, `cfg.AddStreamBehavior<IStreamPipelineBehavior<Req, Res>, X>()` | `o.AddOpenStreamBehavior(...)`, `o.AddStreamBehavior<Req, Res, X>()` |
| Handler lifetime | `cfg.Lifetime` | `o.Lifetime` (mediator, handlers and behaviors) |
| Duplicate handler | not reported | `InvalidOperationException` at registration |
| `Send(object)`, pre/post processors, exception handlers and actions | supported | same interfaces, found by scanning |
| Missing handler | fails at the first `Send` | also at registration with `o.ValidateHandlers = true` |
| Tracing and metrics | not built in | built-in `ActivitySource` and `Meter` |
| License | commercial license for most uses (from v13) | MIT |

## Contributing

See [CONTRIBUTING.md](CONTRIBUTING.md). Issues and pull requests are welcome.

## License

[MIT](LICENSE) © 2026 Emre CIRIK
