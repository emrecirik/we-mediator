# Changelog

All notable changes to this project are documented in this file. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and the project uses
[Semantic Versioning](https://semver.org/).

## [Unreleased]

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
