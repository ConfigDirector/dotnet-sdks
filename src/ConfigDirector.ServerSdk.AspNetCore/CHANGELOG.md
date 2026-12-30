# Changelog

All notable changes to `ConfigDirector.ServerSdk.AspNetCore` are recorded here. Every other package
in this repository keeps its own changelog beside it, covering that package alone.

The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and the package uses
[semantic versioning](https://semver.org/spec/v2.0.0.html). Releases are tagged
`ConfigDirector.ServerSdk.AspNetCore-v<version>`.

## [Unreleased]

## [1.13.0] - 2026-12-30

### Changed

- The client this package registers now evaluates prerequisites. A config with prerequisites runs its
  targeting rules only for a context that meets every one of them, and a context that fails one is
  served the config's not-met value, which `Evaluate` and `ConfigEvaluated` report with the new reason
  `EvaluationReason.PrerequisiteNotMet`. An update that carries a config also calls the watches of
  every config that has it as a prerequisite, directly or through a chain. ConfigDirector sends a
  config's prerequisites only to SDK versions that evaluate them, so upgrading is what makes the
  config's targeting rules apply in an application that references only this package. The change is in
  [`ConfigDirector.ServerSdk`](https://www.nuget.org/packages/ConfigDirector.ServerSdk),
  which this release will require.

## [1.12.0] - 2026-12-15

### Changed

- The client this package registers now computes the IDs it reports to ConfigDirector for in-code
  default values with SHA-384 instead of SHA-256. ConfigDirector resolves IDs reported under either
  algorithm, so nothing changes in what you call or in the values served. The change is in
  [`ConfigDirector.ServerSdk`](https://www.nuget.org/packages/ConfigDirector.ServerSdk), which this
  release will require.
- A telemetry report from the client this package registers is now at most 10,485,760 bytes, the most
  ConfigDirector accepts, so a report is no longer refused whole for its size. A report fills up with
  the tracked events first, then the evaluations, then the captured contexts, and what does not fit is
  dropped at that flush and counted in the report's dropped counts; the client logs one warning per
  report that drops entries this way, naming how many evaluations and captured contexts were left
  out. A report under the limit is sent exactly as before. The client also no longer sends a captured
  context whose identifier or name has more than 256 characters or whose traits are more than 64 KB of
  JSON: the config is still evaluated with the context, and the report counts an invalid context
  submission with the reason, as ConfigDirector counted it on arrival until now. The change is in
  [`ConfigDirector.ServerSdk`](https://www.nuget.org/packages/ConfigDirector.ServerSdk), which this
  release will require.
- A streaming connection or a poll that ConfigDirector rejects, meaning it answers with a 4xx status
  other than 429 such as a 401 for a server SDK key it does not accept or a 404, no longer ends the
  connection of the client this package registers for the life of the application. The client now
  keeps retrying on a rejection schedule whose steps are 1, 2, 4, 8, 16 and 32 minutes, then 60
  minutes every time, and starts over at the first step once a connection or a poll succeeds. When
  a retry is accepted the client becomes ready and the health check reports it healthy, so an
  application recovers without a restart once the cause is repaired. A rejection during startup is
  reported as before, and the error the SDK logs now names the status and the next wait. The change
  is in [`ConfigDirector.ServerSdk`](https://www.nuget.org/packages/ConfigDirector.ServerSdk), which
  this release will require.
- A telemetry report that ConfigDirector rejects, meaning it answers with a 4xx status other than 413
  and 429, no longer ends telemetry for the life of the client this package registers. The client now
  pauses telemetry for the wait of the same schedule, then collects and reports again. The change is
  in [`ConfigDirector.ServerSdk`](https://www.nuget.org/packages/ConfigDirector.ServerSdk), which
  this release will require.

## [1.11.0] - 2026-11-07

### Changed

- Requires [`ConfigDirector.ServerSdk`](https://www.nuget.org/packages/ConfigDirector.ServerSdk)
  1.11.0 or later, which accepts a `DateTime` or a `DateTimeOffset` inside the `Details` of a
  tracked event.

### Fixed

- A request without an `Id` that skips a percentage rollout is now served by the targeting rules
  after it, as it is after a conditional rule it does not match. Since 1.10.0 the skipped rollout
  ended the evaluation and the default targeting rule value was served, even when a later rule
  matched the request. The fix is in `ConfigDirector.ServerSdk` 1.11.0.

## [1.10.0] - 2026-11-06

### Changed

- Requires [`ConfigDirector.ServerSdk`](https://www.nuget.org/packages/ConfigDirector.ServerSdk)
  1.10.0 or later, which adds `Track` and `Evaluate`.
- A request whose context has no `Id`, such as an anonymous request when `WithContext` reads the `Id`
  from the signed-in user, now skips percentage rollouts and gets the default targeting rule value.
  Before, it was served the rollout's first share wider than 0%. The README shows how to keep such a
  request in a rollout.
- The injected `IConfigDirectorClient` has the new `Evaluate` and `EvaluateJson<T>` from
  `ConfigDirector.ServerSdk`, which return the value along with why it was served and its variation.
- The injected `IConfigDirectorClient` has the new `Track` from `ConfigDirector.ServerSdk`, which
  reports to ConfigDirector that something happened, such as a completed checkout.

## [1.9.0] - 2026-10-22

### Added

- Offline mode. With `Connection:Mode` set to `Offline`, `ServerSdkKey` is no longer required, and
  the client serves the values in the JSON file named by `Connection:File`, or the
  `Connection.Values` set in code, without connecting to ConfigDirector or sending anything. A test
  run can switch to a file of values through configuration alone, for example with the environment
  variables `ConfigDirector__Connection__Mode=Offline` and
  `ConfigDirector__Connection__File=./flags/new-checkout-on.json`. Give `Values` in code rather
  than in configuration, which binds every value as a string.
  - `RequireReadyOnStartup` is satisfied as soon as the values are loaded. If they cannot be
    loaded, or `Connection:File` or `Connection.Values` is given in another mode, the host fails to
    start with `ConfigDirectorInitializationException`, whether or not `RequireReadyOnStartup` is
    set. An empty `Connection:File`, such as an environment variable left empty, counts as not
    given.
  - Requires [`ConfigDirector.ServerSdk`](https://www.nuget.org/packages/ConfigDirector.ServerSdk)
    1.9.0 or later, which adds offline mode.

## [1.8.0] - 2026-10-14

### Changed

- Requires [`ConfigDirector.ServerSdk`](https://www.nuget.org/packages/ConfigDirector.ServerSdk)
  1.8.0 or later, which adds `Context.Kind`. A context built by `WithContext` can describe another
  kind of entity than a user, such as a tenant, and a context with an invalid kind is disregarded
  and logged instead of evaluated. The README and the `WithContext` documentation show a context
  with a kind.

## [1.7.1] - 2026-10-05

### Changed

- Requires [`ConfigDirector.ServerSdk`](https://www.nuget.org/packages/ConfigDirector.ServerSdk)
  1.7.1 or later, in which a segment change reaches watches. An application that references only
  this package gets that fix by upgrading it.

## [1.7.0] - 2026-10-05

### Changed

- Requires [`ConfigDirector.ServerSdk`](https://www.nuget.org/packages/ConfigDirector.ServerSdk)
  1.7.0 or later, which evaluates segment conditions in targeting rules. ConfigDirector only sends
  rules with segment conditions to SDK versions that evaluate them, so upgrading is what makes
  rules that use segments apply to an application that references only this package.

## [1.6.0] - 2026-10-01

### Changed

- The README and the `AddConfigDirector` documentation point integration tests at
  `AddConfigDirectorTestClient` from the new `ConfigDirector.ServerSdk.AspNetCore.Testing` package,
  rather than at registering a fake ahead of `AddConfigDirector`, which
  `WebApplicationFactory.ConfigureTestServices` cannot do.
- Requires [`ConfigDirector.ServerSdk`](https://www.nuget.org/packages/ConfigDirector.ServerSdk)
  1.6.0 or later, which carries the polling interval change. A `Connection:PollingInterval` below 1 minute
  no longer fails to bind with an `ArgumentOutOfRangeException`: the configured value binds as
  written, and the client raises it to the 1 minute minimum with one warning. The default stays
  5 minutes.

## [1.5.1] - 2026-09-26

### Fixed

- The telemetry report now carries the application name and version given in `Metadata`, as the
  config requests already did, so the dashboard can show activity graphs per app.

## [1.5.0] - 2026-09-25

### Changed

- Requires [`ConfigDirector.ServerSdk`](https://www.nuget.org/packages/ConfigDirector.ServerSdk)
  1.5.0 or later. A boolean, integer, or float config requested as a `string` now evaluates to the
  default value with the new `EvaluationReason.TypeMismatch` reason, instead of the value's text
  with `FoundMatch`. Reading a JSON config as a `string` still returns its raw document.

## [1.4.0] - 2026-09-23

### Fixed

- Depends on ConfigDirector.ServerSdk 1.4.0 to pick up the conditional rule evaluation fix: multiple conditions in a rule are now ANDed rather than ORed.

## [1.3.1] - 2026-09-22

### Fixed

- The package no longer declares the server SDK's own dependencies as its own. Earlier versions
  listed `Microsoft.Extensions.Logging.Abstractions` and `System.Net.ServerSentEvents` directly at
  the versions the SDK was built against, which could turn into a package downgrade error
  (`NU1605`) in an application whose other packages need newer versions of those assemblies. The
  package now depends only on `ConfigDirector.ServerSdk`.

## [1.3.0] - 2026-09-22

### Changed

- Requires [`ConfigDirector.ServerSdk`](https://www.nuget.org/packages/ConfigDirector.ServerSdk)
  1.3.0 or later. That brings the fix for HTTP 429 responses from the SDK server, which are no
  longer treated as fatal: the client keeps retrying and reconnects once the rate limit clears,
  rather than giving up for the life of the process.

## [1.2.0] - 2026-09-05

### Changed

- Requires [`ConfigDirector.ServerSdk`](https://www.nuget.org/packages/ConfigDirector.ServerSdk)
  1.2.0 or later. That brings the new polling default: `Connection.PollingInterval` now defaults
  to 5 minutes rather than 60 seconds and rejects anything shorter than 1 minute, so a
  configuration section that sets a shorter interval now fails to bind with an
  `ArgumentOutOfRangeException`.

## [1.0.0] - 2026-08-28

Initial release. Targets `net8.0`, and requires
[`ConfigDirector.ServerSdk`](https://www.nuget.org/packages/ConfigDirector.ServerSdk) 1.1.0 or
later.

### Added

- `AddConfigDirector`, which registers one `IConfigDirectorClient` for the application and binds its
  settings from configuration. Four overloads: bind the `ConfigDirector` section by convention, bind
  a section you name, and either of those followed by a delegate that adjusts the result, which is
  where a key held in a secret store belongs.
- `ConfigDirectorOptions`, the configuration-facing settings. It reuses the SDK's own
  `ConnectionOptions` and `TelemetryOptions` rather than restating them, so a setting added to the
  SDK binds here without a change to this package.
- `AppName` and `AppVersion` default to the host's `ApplicationName` and the entry assembly's
  informational version, so targeting rules can match on the application without either being
  configured. Any build metadata suffix is removed, since `1.2.3+9f4c1a` matches no semver rule.
- Connecting to ConfigDirector during startup, as an `IHostedLifecycleService`. Every
  `StartingAsync` completes before any hosted service is started, and the web host is itself a
  hosted service registered while the builder is constructed -- so initialization finishes before
  Kestrel accepts a request, and no request is served config defaults while the first config state
  is still in flight.
- `RequireReadyOnStartup`, off by default. Left off, a host that cannot reach ConfigDirector logs a
  warning and starts anyway, every config resolving to the default its caller supplied, which is
  what the SDK does on its own. Turned on, startup fails with a `ConfigDirectorConnectionException`.
- `WithContext`, which declares once how a request becomes an evaluation `Context`. Actions inject
  an `IConfigDirectorContextAccessor` instead of each rebuilding one. The delegate runs at most
  once per request, so several evaluations in one action cost one call. It is registered only when
  `WithContext` has been called: a silently null context would disable targeting without saying so.
- `AddHealthChecks().AddConfigDirector()`, reporting whether config state has arrived. `Degraded`
  rather than `Unhealthy` by default, since the application still answers every request with each
  config resolving to its caller's default; pass a failure status to say otherwise. A closed client
  always reports unhealthy, since it cannot be reopened.
- Configuration binding runs through the source-generated binder, so the package adds no trimming
  or AOT warnings to a consuming application.

[Unreleased]: https://github.com/ConfigDirector/dotnet-sdks/compare/ConfigDirector.ServerSdk.AspNetCore-v1.13.0...HEAD
[1.13.0]: https://github.com/ConfigDirector/dotnet-sdks/compare/ConfigDirector.ServerSdk.AspNetCore-v1.12.0...ConfigDirector.ServerSdk.AspNetCore-v1.13.0
[1.12.0]: https://github.com/ConfigDirector/dotnet-sdks/compare/ConfigDirector.ServerSdk.AspNetCore-v1.11.0...ConfigDirector.ServerSdk.AspNetCore-v1.12.0
[1.11.0]: https://github.com/ConfigDirector/dotnet-sdks/compare/ConfigDirector.ServerSdk.AspNetCore-v1.10.0...ConfigDirector.ServerSdk.AspNetCore-v1.11.0
[1.10.0]: https://github.com/ConfigDirector/dotnet-sdks/compare/ConfigDirector.ServerSdk.AspNetCore-v1.9.0...ConfigDirector.ServerSdk.AspNetCore-v1.10.0
[1.9.0]: https://github.com/ConfigDirector/dotnet-sdks/compare/ConfigDirector.ServerSdk.AspNetCore-v1.8.0...ConfigDirector.ServerSdk.AspNetCore-v1.9.0
[1.8.0]: https://github.com/ConfigDirector/dotnet-sdks/compare/ConfigDirector.ServerSdk.AspNetCore-v1.7.1...ConfigDirector.ServerSdk.AspNetCore-v1.8.0
[1.7.1]: https://github.com/ConfigDirector/dotnet-sdks/compare/ConfigDirector.ServerSdk.AspNetCore-v1.7.0...ConfigDirector.ServerSdk.AspNetCore-v1.7.1
[1.7.0]: https://github.com/ConfigDirector/dotnet-sdks/compare/ConfigDirector.ServerSdk.AspNetCore-v1.6.0...ConfigDirector.ServerSdk.AspNetCore-v1.7.0
[1.6.0]: https://github.com/ConfigDirector/dotnet-sdks/compare/ConfigDirector.ServerSdk.AspNetCore-v1.5.1...ConfigDirector.ServerSdk.AspNetCore-v1.6.0
[1.5.0]: https://github.com/ConfigDirector/dotnet-sdks/compare/ConfigDirector.ServerSdk.AspNetCore-v1.4.0...ConfigDirector.ServerSdk.AspNetCore-v1.5.0
[1.4.0]: https://github.com/ConfigDirector/dotnet-sdks/compare/ConfigDirector.ServerSdk.AspNetCore-v1.3.1...ConfigDirector.ServerSdk.AspNetCore-v1.4.0
[1.3.1]: https://github.com/ConfigDirector/dotnet-sdks/compare/ConfigDirector.ServerSdk.AspNetCore-v1.3.0...ConfigDirector.ServerSdk.AspNetCore-v1.3.1
[1.3.0]: https://github.com/ConfigDirector/dotnet-sdks/compare/ConfigDirector.ServerSdk.AspNetCore-v1.2.0...ConfigDirector.ServerSdk.AspNetCore-v1.3.0
[1.2.0]: https://github.com/ConfigDirector/dotnet-sdks/compare/ConfigDirector.ServerSdk.AspNetCore-v1.0.0...ConfigDirector.ServerSdk.AspNetCore-v1.2.0
[1.0.0]: https://github.com/ConfigDirector/dotnet-sdks/releases/tag/ConfigDirector.ServerSdk.AspNetCore-v1.0.0
