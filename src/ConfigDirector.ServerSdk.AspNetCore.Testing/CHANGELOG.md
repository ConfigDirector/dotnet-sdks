# Changelog

All notable changes to `ConfigDirector.ServerSdk.AspNetCore.Testing` are recorded here. Every
other package in this repository keeps its own changelog beside it, covering that package alone.

The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/). This package is
released together with `ConfigDirector.ServerSdk.Testing` and `ConfigDirector.ServerSdk` and always
carries the SDK's version: it declares an exact dependency on that version of
`ConfigDirector.ServerSdk.Testing`. All three are published from the
`ConfigDirector.ServerSdk-v<version>` tag.

## [Unreleased]

## [1.13.0] - 2026-12-30

### Changed

- Depends on `ConfigDirector.ServerSdk.Testing` 1.13.0, and through it on
  [`ConfigDirector.ServerSdk`](https://www.nuget.org/packages/ConfigDirector.ServerSdk) 1.13.0,
  which evaluates a config's prerequisites. A test client serves the values a test gives it, which
  have no prerequisites, so nothing changes in a test client.

## [1.12.0] - 2026-12-15

### Changed

- Depends on `ConfigDirector.ServerSdk.Testing` 1.12.0, and through it on
  [`ConfigDirector.ServerSdk`](https://www.nuget.org/packages/ConfigDirector.ServerSdk) 1.12.0.
  Nothing changes in a test client, which makes no request and sends no telemetry.

## [1.11.0] - 2026-11-07

### Changed

- Depends on `ConfigDirector.ServerSdk.Testing` 1.11.0, and through it on
  [`ConfigDirector.ServerSdk`](https://www.nuget.org/packages/ConfigDirector.ServerSdk) 1.11.0, which
  accepts a date inside tracked event details and serves a context without an `Id` by the targeting
  rules after a skipped percentage rollout.

## [1.10.0] - 2026-11-06

### Added

- `TestClient.TrackedEvents`, new in `ConfigDirector.ServerSdk.Testing`, holds the events the
  application under test tracked through the injected `IConfigDirectorClient`.

### Changed

- Depends on `ConfigDirector.ServerSdk.Testing` 1.10.0, and through it on
  [`ConfigDirector.ServerSdk`](https://www.nuget.org/packages/ConfigDirector.ServerSdk) 1.10.0, which
  adds `Track` and `Evaluate`.
- The test client this package registers serves plain values without variations, so
  `ConfigEvaluation.Variation` is null on every evaluation. `Evaluate` and `EvaluateJson<T>`, new in
  `ConfigDirector.ServerSdk`, work on the injected `IConfigDirectorClient` like every other read. The
  testing API is unchanged.

## [1.9.0] - 2026-10-22

### Changed

- Depends on `ConfigDirector.ServerSdk.Testing` 1.9.0, and through it on
  [`ConfigDirector.ServerSdk`](https://www.nuget.org/packages/ConfigDirector.ServerSdk) 1.9.0, which
  adds offline mode. A value a test client cannot take is reported with the reworded messages that
  `ConfigDirector.ServerSdk.Testing` describes. The testing API is unchanged.

## [1.8.0] - 2026-10-14

### Changed

- Depends on `ConfigDirector.ServerSdk.Testing` 1.8.0, and through it on
  [`ConfigDirector.ServerSdk`](https://www.nuget.org/packages/ConfigDirector.ServerSdk) 1.8.0, which
  adds `Context.Kind`. The testing API is unchanged.

## [1.7.1] - 2026-10-05

### Changed

- Depends on `ConfigDirector.ServerSdk.Testing` 1.7.1, and through it on
  [`ConfigDirector.ServerSdk`](https://www.nuget.org/packages/ConfigDirector.ServerSdk) 1.7.1, in which
  a segment change reaches watches. The testing API is unchanged.

## [1.7.0] - 2026-10-05

### Changed

- Depends on `ConfigDirector.ServerSdk.Testing` 1.7.0, and through it on
  [`ConfigDirector.ServerSdk`](https://www.nuget.org/packages/ConfigDirector.ServerSdk) 1.7.0, which
  evaluates segment conditions in targeting rules. The testing API is unchanged.

## [1.6.0] - 2026-10-01

### Added

- `AddConfigDirectorTestClient(testClient)`, which replaces the application's
  `IConfigDirectorClient` registration with the test client's client, supplies a placeholder SDK
  key when none is configured, and leaves startup initialization in place. It works from
  `WebApplicationFactory.ConfigureTestServices`.

[Unreleased]: https://github.com/ConfigDirector/dotnet-sdks/compare/ConfigDirector.ServerSdk-v1.13.0...HEAD
[1.13.0]: https://github.com/ConfigDirector/dotnet-sdks/compare/ConfigDirector.ServerSdk-v1.12.0...ConfigDirector.ServerSdk-v1.13.0
[1.12.0]: https://github.com/ConfigDirector/dotnet-sdks/compare/ConfigDirector.ServerSdk-v1.11.0...ConfigDirector.ServerSdk-v1.12.0
[1.11.0]: https://github.com/ConfigDirector/dotnet-sdks/compare/ConfigDirector.ServerSdk-v1.10.0...ConfigDirector.ServerSdk-v1.11.0
[1.10.0]: https://github.com/ConfigDirector/dotnet-sdks/compare/ConfigDirector.ServerSdk-v1.9.0...ConfigDirector.ServerSdk-v1.10.0
[1.9.0]: https://github.com/ConfigDirector/dotnet-sdks/compare/ConfigDirector.ServerSdk-v1.8.0...ConfigDirector.ServerSdk-v1.9.0
[1.8.0]: https://github.com/ConfigDirector/dotnet-sdks/compare/ConfigDirector.ServerSdk-v1.7.1...ConfigDirector.ServerSdk-v1.8.0
[1.7.1]: https://github.com/ConfigDirector/dotnet-sdks/compare/ConfigDirector.ServerSdk-v1.7.0...ConfigDirector.ServerSdk-v1.7.1
[1.7.0]: https://github.com/ConfigDirector/dotnet-sdks/compare/ConfigDirector.ServerSdk-v1.6.0...ConfigDirector.ServerSdk-v1.7.0
[1.6.0]: https://github.com/ConfigDirector/dotnet-sdks/compare/ConfigDirector.ServerSdk-v1.5.1...ConfigDirector.ServerSdk-v1.6.0
