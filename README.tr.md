# We.Mediator

[![NuGet](https://img.shields.io/nuget/v/We.Mediator.svg)](https://www.nuget.org/packages/We.Mediator)
[![NuGet downloads](https://img.shields.io/nuget/dt/We.Mediator.svg)](https://www.nuget.org/packages/We.Mediator)
[![CI](https://github.com/emrecirik/we-mediator/actions/workflows/ci.yml/badge.svg)](https://github.com/emrecirik/we-mediator/actions/workflows/ci.yml)
[![MIT License](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)
[![.NET 8 | 10](https://img.shields.io/badge/.NET-8%20%7C%2010-512bd4.svg)](https://dotnet.microsoft.com)

[English](README.md)

.NET için ücretsiz, açık kaynak mediator — MIT. MediatR'a büyük ölçüde birebir geçilebilen bir alternatif.

## Özellikler

- Tek handler'lı istekler (`IRequest<TResponse>`) ve değer döndürmeyen istekler (`IRequest` → `Unit`);
  `RequestHandler<TRequest>` taban sınıfıyla void handler düz `Task` döndürebilir
- Pipeline behavior'ları (`IPipelineBehavior<TRequest, TResponse>`), açık generic veya kapalı; kayıt
  sırasıyla çalışır — ilk kaydedilen en dıştadır. Generic kısıtlar dikkate alınır:
  `where TRequest : IAudited` yalnız bu arayüzü uygulayan istekleri sarar
- Birden çok handler'lı bildirimler ve üç yayın stratejisi: `Sequential` (ilk hatada durur),
  `SequentialAll` (hepsini çalıştırır, sonra `AggregateException` fırlatır) ve `Parallel`
  (`Task.WhenAll`)
- Akış istekleri (`IStreamRequest<T>` → `IAsyncEnumerable<T>`)
- Assembly taraması istek, bildirim ve akış handler'larını kaydeder; aynı isteğe iki handler
  **kayıt anında** hata verir, ilk çağrıda değil
- Her yerde `CancellationToken` — `next()`'i token'sız çağıran bir behavior bile çağıranın token'ını
  handler'a ulaştırır
- Tek bağımlılık: `Microsoft.Extensions.DependencyInjection.Abstractions`. `dynamic` yok; reflection
  istek tipi başına bir kez, sonra önbellekteki sarmalayıcı
- `net8.0` ve `net10.0`, nullable açıklamalı, SourceLink

## Kurulum

```bash
dotnet add package We.Mediator
```

## Hızlı başlangıç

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

// Yanıt döndüren bir istek.
public sealed record Greet(string Name) : IRequest<string>;

public sealed class GreetHandler : IRequestHandler<Greet, string>
{
    public Task<string> Handle(Greet request, CancellationToken cancellationToken)
        => Task.FromResult($"Hello, {request.Name}!");
}

// Yanıt döndürmeyen bir istek.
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

Bildirim ve akışları da içeren tam program: [samples/We.Mediator.Sample](samples/We.Mediator.Sample/Program.cs).

İhtiyaç duyduğunuz yere `IMediator` veya daha dar `ISender` / `IPublisher` enjekte edin.

## Pipeline behavior'ları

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
    options.AddOpenBehavior(typeof(LoggingBehavior<,>));       // en dışta
    options.AddOpenBehavior(typeof(ValidationBehavior<,>));
    options.AddBehavior<CreateOrder, Unit, OrderAuditBehavior>(); // en içte, yalnız CreateOrder
});
```

Bir behavior `next`'i çağırmadan dönerek pipeline'ı kısa devre yapar (önbellek isabeti, başarısız
doğrulama). Behavior'lar taramayla bulunmaz — siz listelersiniz, böylece sıraları açıktır.

## Bildirimler

```csharp
public sealed record OrderCreated(int Id) : INotification;

public sealed class SendEmail : INotificationHandler<OrderCreated>
{
    public Task Handle(OrderCreated notification, CancellationToken cancellationToken) => /* ... */ Task.CompletedTask;
}

await mediator.Publish(new OrderCreated(42));
```

| `PublishStrategy` | Davranış |
| --- | --- |
| `Sequential` (varsayılan) | Handler'lar sırayla; ilk hata kalanları durdurur ve olduğu gibi fırlatılır. |
| `SequentialAll` | Sırayla; tüm handler'lar çalışır, sonra bütün hataları içeren `AggregateException` fırlatılır. |
| `Parallel` | Tüm handler'lar aynı anda başlar (`Task.WhenAll`); ilk hata fırlatılır. |

```csharp
services.AddWeMediator(o =>
{
    o.RegisterServicesFromAssemblyContaining<Program>();
    o.PublishStrategy = NotificationPublishStrategy.SequentialAll;
});
```

Handler'lar bildirimin çalışma zamanı tipine göre bulunur; `INotification` olarak tiplenmiş bir değer
de somut handler'larına ulaşır. Handler'ı olmayan bir bildirimi yayınlamak hiçbir şey yapmaz.

## Akışlar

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

## MediatR'dan geçiş

Handler kodunun çoğu namespace değişikliğinden sonra olduğu gibi derlenir. Farklar:

| | MediatR 12.x | We.Mediator |
| --- | --- | --- |
| Paket | `MediatR` | `We.Mediator` |
| Namespace | `using MediatR;` | `using We.Mediator;` |
| Kayıt | `services.AddMediatR(cfg => ...)` | `services.AddWeMediator(o => ...)` |
| Seçenek sınıfı | `MediatRServiceConfiguration` | `WeMediatorOptions` |
| Assembly tarama | `cfg.RegisterServicesFromAssembly(...)` | aynı ad |
| Açık behavior | `cfg.AddOpenBehavior(typeof(X<,>))` | aynı ad |
| Kapalı behavior | `cfg.AddBehavior<IPipelineBehavior<Req, Res>, X>()` | `o.AddBehavior<Req, Res, X>()` |
| Void istek | `IRequest` (`Unit` yok) | `IRequest`, `IRequest<Unit>`'tir; `Send` `Task<Unit>` döndürür |
| Void handler | `IRequestHandler<T>` ve `Task Handle(...)` | `RequestHandler<T>`'den türetip `override Task Handle(...)`, ya da `Task<Unit>` döndüren `IRequestHandler<T>` |
| Yayın stratejisi | `cfg.NotificationPublisher = new TaskWhenAllPublisher()` | `o.PublishStrategy = NotificationPublishStrategy.Parallel` |
| Handler ömrü | `cfg.Lifetime` | `o.Lifetime` (mediator, handler'lar ve behavior'lar) |
| Çift handler | bildirilmez | kayıt anında `InvalidOperationException` |
| `Send(object)`, akış behavior'ları, pre/post processor'lar, exception handler'lar | var | yok — pipeline behavior kullanın |
| Lisans | çoğu kullanım için ticari lisans (v13'ten itibaren) | MIT |

## Katkı

[CONTRIBUTING.md](CONTRIBUTING.md)'ye bakın. Issue ve pull request'ler memnuniyetle karşılanır.

## Lisans

[MIT](LICENSE) © 2026 Emre CIRIK
