# Changelog

All notable changes to this project are documented in this file. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and the project uses
[Semantic Versioning](https://semver.org/).

## [Unreleased]

## 0.2.0 — 2026-12-25

### Added

- Stream behaviors: `IStreamPipelineBehavior<TRequest, TResponse>` and `StreamHandlerDelegate<T>`,
  registered with `AddOpenStreamBehavior` or `AddStreamBehavior<TRequest, TResponse, TBehavior>`.
- Request pre/post processors (`IRequestPreProcessor<TRequest>`, `IRequestPostProcessor<TRequest, TResponse>`),
  run just around the handler inside the pipeline behaviors.
- Exception handlers (`IRequestExceptionHandler<TRequest, TResponse, TException>`,
  `RequestExceptionHandlerState<T>`) that can return a response instead of throwing, and exception
  actions (`IRequestExceptionAction<TRequest, TException>`) that run before an unhandled exception is
  rethrown. Processors and exception handlers are found by assembly scanning, open generic ones included.
- `ISender.Send(object)`, `ISender.CreateStream(object)` and `IPublisher.Publish(object)` for
  messages whose type is known only at run time (default interface methods, so existing
  implementations still compile).
- Custom notification publishers: `INotificationPublisher`, `NotificationHandlerExecutor` and
  `WeMediatorOptions.UseNotificationPublisher<T>()`.
- OpenTelemetry tracing and metrics with no new dependency: an activity per `Send`/`Publish` and the
  `we_mediator.request.duration` histogram; names in `WeMediatorDiagnostics`.
- `WeMediatorOptions.ValidateHandlers`: registration fails, listing every request and stream request
  in the scanned assemblies that has no handler.

### Changed

- A request handler or behavior that throws synchronously now surfaces as a faulted task from `Send`
  instead of a synchronous throw, so exception handlers see it. `await` behaves the same.

## 0.1.2 — 2026-12-07

### Changed

- NuGet package ID is now `WeMediator` (the `We.` prefix is reserved on nuget.org). The namespace stays `We.Mediator`; no code changes.

## 0.1.1 — 2026-12-07

### Fixed

- First nuget.org release: 0.1.0 could not be published (nuget.org reported the version as already existing); no code changes.
- Release workflow fails when nuget.org rejects the push instead of silently skipping it.

## 0.1.0 — 2026-12-06

### Added

- First release: a free, MIT-licensed mediator for .NET 8 and .NET 10.
- Requests (`IRequest<TResponse>`, `IRequestHandler<TRequest, TResponse>`) and void requests
  (`IRequest`, `IRequestHandler<TRequest>`, `RequestHandler<TRequest>`, `Unit`).
- Pipeline behaviors (`IPipelineBehavior<TRequest, TResponse>`), open generic (`AddOpenBehavior`) or
  closed (`AddBehavior<TRequest, TResponse, TBehavior>`), run in registration order with the first
  registered outermost. A behavior that calls `next()` without a token passes the caller's token on.
- Notifications (`INotification`, `INotificationHandler<T>`) with three publish strategies:
  `Sequential`, `SequentialAll` and `Parallel`.
- Stream requests (`IStreamRequest<T>`, `IStreamRequestHandler<TRequest, T>`, `ISender.CreateStream`).
- `services.AddWeMediator(o => ...)`: assembly scanning for request, notification and stream
  handlers, configurable lifetime, and an `InvalidOperationException` at registration when a request
  has two handlers.
