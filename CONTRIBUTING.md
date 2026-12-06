# Contributing

Thanks for considering a contribution to `We.Mediator`.

## Setup

Install the .NET 10 SDK (see `global.json`); the .NET 8 runtime is needed to run the tests on
`net8.0` too.

## Development loop

```bash
dotnet build -c Release                                   # library, tests and sample
dotnet test -c Release --collect:"XPlat Code Coverage"    # unit tests on net8.0 and net10.0
dotnet run --project samples/We.Mediator.Sample           # see it work end to end
dotnet pack -c Release -o artifacts                       # the NuGet package
```

## Guidelines

- The public API is a contract: add to it, do not rename or remove. A breaking change needs a new
  major version and a line in `CHANGELOG.md`.
- The only runtime dependency is `Microsoft.Extensions.DependencyInjection.Abstractions`. Do not add
  another.
- No reflection on the hot path beyond the per-request-type wrapper cache; no `dynamic`.
- Every public member has an XML doc comment (the build fails without one). Comments and
  identifiers are in English.
- Add or update tests in `tests/We.Mediator.Tests` for any behavioral change, using xunit's `Assert`.
  Keep line coverage of `src` at 90% or higher.
- Run `dotnet build -c Release` and `dotnet test -c Release` before opening a PR — both must be
  clean (warnings are errors). CI runs the same steps on Windows and Ubuntu, plus `dotnet pack`.
- Add a line under `## [Unreleased]` in `CHANGELOG.md`.

## Reporting issues

Please include: .NET version, `We.Mediator` version, a minimal reproduction (a small repo or a
single test), and the expected vs. actual behavior.
