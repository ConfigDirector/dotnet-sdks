# Changelog

All notable changes to `ConfigDirector.OpenFeature.ServerProvider` are recorded here. Every other
package in this repository keeps its own changelog beside it, covering that package alone.

The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and the package uses
[semantic versioning](https://semver.org/spec/v2.0.0.html). Releases are tagged
`ConfigDirector.OpenFeature.ServerProvider-v<version>`.

## [Unreleased]

## [1.10.0] - 2026-12-30

### Added

- Configs can now have prerequisites. A config with prerequisites runs its targeting rules only for a
  context that meets every one of them: each prerequisite names another config and the values it has
  to serve that context, or must not serve it. The server SDK the provider depends on checks them
  locally, before any targeting rule. A context that fails a prerequisite resolves to the config's
  not-met value with the OpenFeature reason `DEFAULT`, as a skipped percentage rollout does, and with
  the not-met value's variant: its variation's name, or its value ID for an unnamed variation or a
  config without variations. A prerequisite is also not met when its config is not among the configs
  the SDK was sent, or when checking it would evaluate a sixth config of a chain of prerequisites.
  Checking a prerequisite is not an evaluation of the config it names, and ConfigDirector counts no
  evaluation of it.
- ConfigDirector sends a config's prerequisites only to provider versions that evaluate them. An
  earlier version is sent the config with no targeting rules and the not-met value as its default
  targeting rule value, so it serves every context the not-met value: upgrading is what makes the
  config's targeting rules apply to the contexts that meet its prerequisites.

### Changed

- `PROVIDER_CONFIGURATION_CHANGED` now lists in `FlagsChanged` the flags that depend on a config an
  update carried: every config that has it as a prerequisite, directly or through a chain, beside the
  configs the update carried. The same holds when an update carries a segment that the targeting rules
  of a prerequisite config use, and when an update gives a prerequisite config's key to another
  config. The change is in
  [`ConfigDirector.ServerSdk`](https://www.nuget.org/packages/ConfigDirector.ServerSdk),
  which this release will require.

## [1.9.0] - 2026-12-15

### Changed

- The provider now computes the IDs it reports to ConfigDirector for in-code default values with
  SHA-384 instead of SHA-256. ConfigDirector resolves IDs reported under either algorithm, so nothing
  changes in what you call or in the values served. The change is in
  [`ConfigDirector.ServerSdk`](https://www.nuget.org/packages/ConfigDirector.ServerSdk), which this
  release will require.
- A telemetry report is now at most 10,485,760 bytes, the most ConfigDirector accepts, so a report is
  no longer refused whole for its size. A report fills up with the tracked events first, then the
  evaluations, then the captured contexts, and what does not fit is dropped at that flush and counted
  in the report's dropped counts; the provider logs one warning per report that drops entries this
  way, naming how many evaluations and captured contexts were left out. A report under the limit is
  sent exactly as before. The provider also no longer sends a captured context whose identifier or
  name has more than 256 characters or whose traits are more than 64 KB of JSON: the config is still
  evaluated with the context, and the report counts an invalid context submission with the reason, as
  ConfigDirector counted it on arrival until now. The change is in
  [`ConfigDirector.ServerSdk`](https://www.nuget.org/packages/ConfigDirector.ServerSdk), which this
  release will require.
- A streaming connection or a poll that ConfigDirector rejects, meaning it answers with a 4xx status
  other than 429 such as a 401 for a server SDK key it does not accept or a 404, no longer ends the
  connection for the life of the provider. The provider now keeps retrying on a rejection schedule
  whose steps are 1, 2, 4, 8, 16 and 32 minutes, then 60 minutes every time, counted by the rejections
  in a row, and it starts over at the first step once a connection or a poll succeeds. Each wait is a
  random length between half its step and the whole step. In polling mode the next poll after a
  rejected one waits the longer of the polling interval and the rejection wait, and polling returns to
  its interval once a poll is accepted. When a retry is accepted the provider emits `PROVIDER_READY`
  and serves the configs' values, so an application recovers without a restart once the cause is
  repaired. Shutting the provider down ends the retries. The change is in
  [`ConfigDirector.ServerSdk`](https://www.nuget.org/packages/ConfigDirector.ServerSdk), which this
  release will require.
- The first rejection in a row is reported as before: initialization fails with
  `ProviderNotReadyException`, OpenFeature reports the `Error` status with a `PROVIDER_ERROR` event,
  and an error is logged. The logged message now names the status and the next wait, for example
  'Connection failed with status: 401. The client will try again in 45 seconds.', where it said the
  error was unrecoverable; in polling mode it still carries ConfigDirector's answer in parentheses.
  Each later rejection in a row logs one warning naming the next wait. The change is in
  [`ConfigDirector.ServerSdk`](https://www.nuget.org/packages/ConfigDirector.ServerSdk), which this
  release will require.
- A telemetry report that ConfigDirector rejects, meaning it answers with a 4xx status other than 413
  and 429, no longer ends telemetry for the life of the provider. The provider now pauses telemetry for
  the wait of the same schedule, counted by the rejected reports in a row: it discards the telemetry
  it holds, collects and sends nothing during the pause, then collects again and reports at its next
  flush. The count starts over once a report is accepted. Evaluations and tracked events during a
  pause are not reported and are not counted as dropped. Each rejected report logs one warning naming
  the pause, for example 'A telemetry report was rejected with status 401. Telemetry is paused for 45
  seconds.' A report rejected while the provider is shutting down logs the warning without a pause.
  While telemetry is paused, the error for a context with an invalid kind is logged once per kind for
  the pause, and again after it; it was logged for every evaluation after telemetry ended. The change
  is in [`ConfigDirector.ServerSdk`](https://www.nuget.org/packages/ConfigDirector.ServerSdk), which
  this release will require.

## [1.8.1] - 2026-11-07

### Fixed

- An evaluation context with neither a targeting key nor an `id` that skips a percentage rollout is
  now resolved by the targeting rules after it, as it is after a conditional rule it does not match.
  Since 1.8.0 the skipped rollout ended the evaluation and the flag resolved to the default targeting
  rule value, even when a later rule matched the context. A later rule that applies resolves with the
  reason `TARGETING_MATCH`; `DEFAULT` stays for a context resolved to the default targeting rule
  value after a skipped rollout.
- Requires [`ConfigDirector.ServerSdk`](https://www.nuget.org/packages/ConfigDirector.ServerSdk)
  1.11.0 or later, which carries the fix.

## [1.8.0] - 2026-11-06

### Added

- The provider now implements OpenFeature's tracking. `client.Track(eventName, context, details)`
  reports to ConfigDirector that something happened, such as a completed checkout, so ConfigDirector
  can show it on the live feed and count it for each variation of a running experiment. Before, a
  `Track` call did nothing. The `Value` of the tracking event details is sent as the event's value,
  their other attributes as its details, and the targeting key (or `id` attribute) and `kind` of the
  merged evaluation context as the context the event happened for. A `DateTime` in the attributes is
  sent as ISO 8601 text.
- An event counts for an experiment only when its evaluation context has the targeting key the
  experiment's flag was evaluated with. Without one, the event is still reported. The targeting key
  of a context marked `anonymous` is not sent.
- Tracked events are sent with the next telemetry batch, at most 1,000 per batch; events beyond that
  are not reported. An event whose name does not have 1 to 150 characters is not reported. Details
  with more than 20 top-level keys or larger than 1 KB as JSON, and a value that is not a finite
  number, are left out and the event is still reported. A number in the attributes that is not finite
  is sent as null. Each of these logs one warning per telemetry batch, except the null. `Track` does
  nothing in `ConnectionMode.Offline`. OpenFeature's client throws on a null, empty or whitespace
  event name before the provider is called.
- The evaluation counts the provider sends to ConfigDirector now say which variation was served, and
  which percentage rollout and share served it, so ConfigDirector can count the contexts each
  variation of an experiment reached.

### Changed

- Requires [`ConfigDirector.ServerSdk`](https://www.nuget.org/packages/ConfigDirector.ServerSdk)
  1.10.0 or later, which adds `Track` and `Evaluate`.
- The `Variant` in evaluation details is now the variation's name when the config has variations and
  the variation served has a name, such as `treatment`. Before, it was always the value ID. It stays
  the value ID for a config without variations and for an unnamed variation. If you send `Variant` to
  an analytics tool, an experiment's evaluations now show up under the variation names.
- An evaluation context with neither a targeting key nor an `id` now skips percentage rollouts. The
  flag resolves to the default targeting rule value with `Reason.Default`, and the targeting rules
  after the rollout are not tried. Before, every such context was served the rollout's first share
  wider than 0%. Give an anonymous context a stable targeting key, such as a session ID, to keep it
  in a rollout. A rule that serves a single value still applies to a context without one.
- Telemetry reports now write text outside ASCII, and the characters `+`, `<`, `>`, `&` and `'`, as
  they are rather than as escape sequences, so they are smaller. Emoji stay escaped everywhere but in
  a tracked event's details.

### Fixed

- A telemetry report larger than ConfigDirector accepts is now discarded with a warning, and the next
  report is still sent. Before, the provider stopped sending telemetry until the application
  restarted.
- Shutting the provider down now lets a telemetry report already being sent finish, which takes at
  most 5 seconds if ConfigDirector is not answering. Before, it was cut off and what it held could be
  lost.
- When `GetObjectValueAsync` returns the in-code default value because the config's JSON has another
  shape, the evaluation counts sent to ConfigDirector now say so, with the reason `invalid-json`.
  Before, they said the value from ConfigDirector was served. The error message now names
  `invalid-json` too, as it does for a value that is not JSON at all, instead of the shape.

## [1.7.0] - 2026-10-28

### Changed

- When no config arrives within the connection timeout, initialization now fails: the provider
  reports the `Error` status, with a `ProviderError` event, until config arrives, then `Ready`.
  `SetProviderAsync` still completes. Before, the provider reported `Ready` while serving in-code
  default values, then `Ready` again once config arrived.

### Fixed

- After an initialization that the caller cancelled, the provider now reports `Ready` once config
  arrives, instead of staying in the `Error` status.
- `GetObjectValueAsync` with a structure as the in-code default value now resolves to the value
  ConfigDirector serves only when that value is a JSON object, and with a list only when it is a
  JSON array. Any other value, such as `42`, `"text"`, `true` or `null`, gives the in-code default
  value with `ErrorType.TypeMismatch`, so error hooks run. Before, that value reached the
  application as the flag's value with `Reason.TargetingMatch`. With an in-code default value of
  any other kind, the flag still resolves to whatever JSON the config holds.

## [1.6.0] - 2026-10-22

### Added

- Offline mode, through the SDK's `ConnectionMode.Offline`: the provider never connects to
  ConfigDirector and serves the values it was given, from a JSON file or inline, sending nothing.
  `new ConfigDirectorProvider(ConfigDirectorClientOptions)` builds a provider without a server SDK
  key, which only offline mode allows, and the other constructors accept a null or empty key in
  offline mode. If the offline values cannot be loaded, initialization fails: `SetProviderAsync`
  still returns, OpenFeature puts the provider in its error state and emits `PROVIDER_ERROR` with
  the reason, and evaluations return their in-code default values with `ProviderNotReady`. Requires
  [`ConfigDirector.ServerSdk`](https://www.nuget.org/packages/ConfigDirector.ServerSdk) 1.9.0 or
  later.

### Changed

- `new ConfigDirectorProvider(null)` no longer compiles, because `null` now matches both
  one-argument constructors. `new ConfigDirectorProvider((string?)null)` throws
  `ArgumentNullException` as before.

## [1.5.0] - 2026-10-14

### Added

- A top-level `kind` field of the evaluation context, beside the targeting key, becomes the
  ConfigDirector context's kind. It is read the way `id` is: a string as written, a number, boolean
  or date as its text, and a null, structure or list is ignored. An omitted kind means `user`, and
  a `kind` inside `traits` stays an ordinary trait. A context whose kind is invalid is disregarded:
  the flag resolves successfully to its value for no context, and the SDK logs an error. Requires
  [`ConfigDirector.ServerSdk`](https://www.nuget.org/packages/ConfigDirector.ServerSdk) 1.8.0 or later.

## [1.4.1] - 2026-10-05

### Fixed

- A segment change now emits `PROVIDER_CONFIGURATION_CHANGED` with the affected flags in
  `FlagsChanged`: every flag whose targeting rules use the changed segment. Before, editing a
  segment or one of its environment overrides emitted the event with an empty `FlagsChanged`.
  Requires [`ConfigDirector.ServerSdk`](https://www.nuget.org/packages/ConfigDirector.ServerSdk)
  1.7.1 or later, which reports those flags in `ConfigsUpdatedEventArgs.Keys`.

## [1.4.0] - 2026-10-05

### Added

- Targeting rules can now use segments: the provider evaluates segment conditions through the
  server SDK it depends on, which reads the payload's segments. Requires
  [`ConfigDirector.ServerSdk`](https://www.nuget.org/packages/ConfigDirector.ServerSdk) 1.7.0 or
  later. ConfigDirector only sends rules with segment conditions to provider versions that evaluate
  them, so upgrading is what makes rules that use segments apply to this application.

## [1.3.0] - 2026-10-01

### Changed

- `PROVIDER_CONFIGURATION_CHANGED` now lists the flags a full update removed in `FlagsChanged`,
  after the flags the update carried. Before, a removed flag was not reported as changed. Requires
  [`ConfigDirector.ServerSdk`](https://www.nuget.org/packages/ConfigDirector.ServerSdk) 1.6.0 or later.

- Default a percentage rollout to bucket 0 when there is no context identifier provided, rather than randomly assign on each evaluation.

## [1.2.1] - 2026-09-26

### Changed

- Requires [`ConfigDirector.ServerSdk`](https://www.nuget.org/packages/ConfigDirector.ServerSdk)
  1.5.1 or later. Telemetry reports now include the app name and version.

## [1.2.0] - 2026-09-25

### Changed

- Requires [`ConfigDirector.ServerSdk`](https://www.nuget.org/packages/ConfigDirector.ServerSdk)
  1.5.0 or later. A boolean, integer, or float flag resolved as a string now returns the default
  value with the `TypeMismatch` error, as resolving a string flag as a number already did, instead
  of the value's text as a targeting match. Resolving a JSON flag as a string still returns its raw
  document.

## [1.1.0] - 2026-09-23

### Fixed

- Depends on ConfigDirector.ServerSdk 1.4.0 to pick up the conditional rule evaluation fix: multiple conditions in a rule are now ANDed rather than ORed.

## [1.0.1] - 2026-09-22

### Fixed

- The package no longer declares the server SDK's own dependencies as its own. Version 1.0.0
  listed `Microsoft.Extensions.Logging.Abstractions` 8.0.3 directly, which made restoring it into
  a .NET 9 or .NET 10 application fail with a package downgrade error (`NU1605`), because the
  OpenFeature SDK's asset for those runtimes needs a newer version of that assembly. The package
  now depends only on `ConfigDirector.ServerSdk` and `OpenFeature`, and restores on every runtime
  they support.

## [1.0.0] - 2026-09-22

Initial release. Targets `netstandard2.0` and `net8.0`, and requires
[`ConfigDirector.ServerSdk`](https://www.nuget.org/packages/ConfigDirector.ServerSdk) 1.3.0 or
later and [`OpenFeature`](https://www.nuget.org/packages/OpenFeature) 2.14.1 or later.

### Added

- `ConfigDirectorProvider`, an OpenFeature `FeatureProvider` that owns a `ConfigDirectorClient`.
  It connects when OpenFeature initializes it, closes when OpenFeature shuts it down, and accepts
  the same `ConfigDirectorClientOptions` the client does.
- Boolean, string, integer, double and structure resolution. A match reports
  `TARGETING_MATCH` with the value id as the variant; a config the server does not know reports
  `FLAG_NOT_FOUND`; a value of another type reports `TYPE_MISMATCH`; and an evaluation before the
  first config state arrives reports `PROVIDER_NOT_READY`.
- The evaluation context maps onto the ConfigDirector context: the targeting key or an `id`
  attribute, `name`, a `traits` structure and a boolean `anonymous`.
- `PROVIDER_CONFIGURATION_CHANGED` with the keys each update carried, and `PROVIDER_READY` when
  config state arrives after initialization timed out.
- The provider identifies itself to ConfigDirector as `dotnet-openfeature-server-provider` with its
  own version.

[Unreleased]: https://github.com/ConfigDirector/dotnet-sdks/compare/ConfigDirector.OpenFeature.ServerProvider-v1.10.0...HEAD
[1.10.0]: https://github.com/ConfigDirector/dotnet-sdks/compare/ConfigDirector.OpenFeature.ServerProvider-v1.9.0...ConfigDirector.OpenFeature.ServerProvider-v1.10.0
[1.9.0]: https://github.com/ConfigDirector/dotnet-sdks/compare/ConfigDirector.OpenFeature.ServerProvider-v1.8.1...ConfigDirector.OpenFeature.ServerProvider-v1.9.0
[1.8.1]: https://github.com/ConfigDirector/dotnet-sdks/compare/ConfigDirector.OpenFeature.ServerProvider-v1.8.0...ConfigDirector.OpenFeature.ServerProvider-v1.8.1
[1.8.0]: https://github.com/ConfigDirector/dotnet-sdks/compare/ConfigDirector.OpenFeature.ServerProvider-v1.7.0...ConfigDirector.OpenFeature.ServerProvider-v1.8.0
[1.7.0]: https://github.com/ConfigDirector/dotnet-sdks/compare/ConfigDirector.OpenFeature.ServerProvider-v1.6.0...ConfigDirector.OpenFeature.ServerProvider-v1.7.0
[1.6.0]: https://github.com/ConfigDirector/dotnet-sdks/compare/ConfigDirector.OpenFeature.ServerProvider-v1.5.0...ConfigDirector.OpenFeature.ServerProvider-v1.6.0
[1.5.0]: https://github.com/ConfigDirector/dotnet-sdks/compare/ConfigDirector.OpenFeature.ServerProvider-v1.4.1...ConfigDirector.OpenFeature.ServerProvider-v1.5.0
[1.4.1]: https://github.com/ConfigDirector/dotnet-sdks/compare/ConfigDirector.OpenFeature.ServerProvider-v1.4.0...ConfigDirector.OpenFeature.ServerProvider-v1.4.1
[1.4.0]: https://github.com/ConfigDirector/dotnet-sdks/compare/ConfigDirector.OpenFeature.ServerProvider-v1.3.0...ConfigDirector.OpenFeature.ServerProvider-v1.4.0
[1.3.0]: https://github.com/ConfigDirector/dotnet-sdks/compare/ConfigDirector.OpenFeature.ServerProvider-v1.2.1...ConfigDirector.OpenFeature.ServerProvider-v1.3.0
[1.2.0]: https://github.com/ConfigDirector/dotnet-sdks/compare/ConfigDirector.OpenFeature.ServerProvider-v1.1.0...ConfigDirector.OpenFeature.ServerProvider-v1.2.0
[1.1.0]: https://github.com/ConfigDirector/dotnet-sdks/compare/ConfigDirector.OpenFeature.ServerProvider-v1.0.1...ConfigDirector.OpenFeature.ServerProvider-v1.1.0
[1.0.1]: https://github.com/ConfigDirector/dotnet-sdks/compare/ConfigDirector.OpenFeature.ServerProvider-v1.0.0...ConfigDirector.OpenFeature.ServerProvider-v1.0.1
[1.0.0]: https://github.com/ConfigDirector/dotnet-sdks/releases/tag/ConfigDirector.OpenFeature.ServerProvider-v1.0.0
