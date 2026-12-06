using Microsoft.Extensions.DependencyInjection;
using We.Mediator;

var services = new ServiceCollection();
services.AddWeMediator(options =>
{
    options.RegisterServicesFromAssemblyContaining<Program>();
    options.AddOpenBehavior(typeof(LoggingBehavior<,>));
});

using var provider = services.BuildServiceProvider();
var mediator = provider.GetRequiredService<IMediator>();

var greeting = await mediator.Send(new Greet("World"));
Console.WriteLine(greeting);

await mediator.Send(new CreateOrder(42));
await mediator.Publish(new OrderCreated(42));

await foreach (var n in mediator.CreateStream(new Countdown(3)))
{
    Console.WriteLine($"Countdown: {n}");
}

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

// A notification with two handlers.
public sealed record OrderCreated(int Id) : INotification;

public sealed class SendEmail : INotificationHandler<OrderCreated>
{
    public Task Handle(OrderCreated notification, CancellationToken cancellationToken)
    {
        Console.WriteLine($"Email sent for order {notification.Id}");
        return Task.CompletedTask;
    }
}

public sealed class UpdateStock : INotificationHandler<OrderCreated>
{
    public Task Handle(OrderCreated notification, CancellationToken cancellationToken)
    {
        Console.WriteLine($"Stock updated for order {notification.Id}");
        return Task.CompletedTask;
    }
}

// A stream request.
public sealed record Countdown(int From) : IStreamRequest<int>;

public sealed class CountdownHandler : IStreamRequestHandler<Countdown, int>
{
    public async IAsyncEnumerable<int> Handle(Countdown request, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        for (var i = request.From; i > 0; i--)
        {
            await Task.Delay(10, cancellationToken);
            yield return i;
        }
    }
}

// A pipeline behavior that runs around every request.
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
