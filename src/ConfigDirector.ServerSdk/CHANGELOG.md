# Changelog

All notable changes to `ConfigDirector.ServerSdk` are recorded here. Every other package in this
repository keeps its own changelog beside it, covering that package alone.

The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and the package uses
[semantic versioning](https://semver.org/spec/v2.0.0.html). Releases are tagged
`ConfigDirector.ServerSdk-v<version>`; 1.0.0 predates that scheme and is tagged `v1.0.0`.

## [Unreleased]

## [1.13.0] - 2026-12-30

### Added

- Configs can now have prerequisites. A config with prerequisites runs its targeting rules only for a
  context that meets every one of them: each prerequisite names another config and the values it has
  to serve that context, or must not serve it. The SDK checks them locally, before any targeting
  rule. A context that fails a prerequisite is served the config's not-met value: `GetValue`,
  `GetJsonValue<T>`, `Evaluate`, `EvaluateJson<T>`, watches and `GetAllConfigs` return it, with its
  value ID and variation where they carry one, and `Evaluate`, `EvaluateJson<T>` and
  `ConfigEvaluated` report it with the new reason `EvaluationReason.PrerequisiteNotMet` and
  `IsDefault` false. A not-met value that cannot be read as the requested type returns the in-code
  default value with the reason any other such value gets, for example `InvalidNumber`. A
  prerequisite is also not met when its config is not among the configs the SDK was sent, or when
  checking it would evaluate a sixth config of a chain of prerequisites. A prerequisite on a
  renamed config is checked against the newest definition the SDK was sent for that config, under
  its current key or an old one.
- Checking a prerequisite is not an evaluation of the config it names: `ConfigEvaluated` is not raised
  for that config, and ConfigDirector counts no evaluation of it. The evaluation ConfigDirector
  receives for the config that was read carries the not-met value and the reason, and no percentage
  rollout or share.
- `EvaluationReason.PrerequisiteNotMet`: a `switch` that handles every reason needs a case for it. It
  is the last member, so the numeric values of the others are unchanged. ConfigDirector sends a
  config's prerequisites only to SDK versions that evaluate them. An earlier version is sent the
  config with no targeting rules and the not-met value as its default targeting rule value, so it
  serves every context the not-met value: upgrading is what makes the config's targeting rules apply
  to the contexts that meet its prerequisites.

### Changed

- A change to a config now reaches the watches of the configs that depend on it. When an update from
  the server carries a config, the watches of every config that has it as a prerequisite, directly or
  through a chain, are called with the newly evaluated value, and `ConfigsUpdatedEventArgs.Keys` lists
  those configs beside the configs the update carried. The same holds when an update carries a segment
  that the targeting rules of a prerequisite config use, and when an update gives a prerequisite
  config's key to another config.

## [1.12.0] - 2026-12-15

### Changed

- The SDK now computes the IDs it reports to ConfigDirector for in-code default values with SHA-384
  instead of SHA-256. ConfigDirector resolves IDs reported under either algorithm, so nothing changes
  in what you call or in the values served.
- A telemetry report is now at most 10,485,760 bytes, the most ConfigDirector accepts, so a report is
  no longer refused whole for its size. A report fills up with the tracked events first, then the
  evaluations, then the captured contexts, and what does not fit is dropped at that flush and counted
  in the report's dropped counts; the SDK logs one warning per report that drops entries this way,
  EventId 5 `SizeLimitReached`, naming how many evaluations and captured contexts were left out. A
  report under the limit is sent exactly as before. The SDK also no longer sends a captured context
  whose identifier or name has more than 256 characters or whose traits are more than 64 KB of JSON:
  the config is still evaluated with the context, and the report counts an invalid context submission
  with the reason, as ConfigDirector counted it on arrival until now.
- A streaming connection or a poll that ConfigDirector rejects, meaning it answers with a 4xx status
  other than 429 such as a 401 for a server SDK key it does not accept or a 404, no longer ends the
  connection for the life of the client. The client now keeps retrying on a rejection schedule whose
  steps are 1, 2, 4, 8, 16 and 32 minutes, then 60 minutes every time, counted by the rejections in
  a row, and it starts over at the first step once a connection or a poll succeeds. Each wait is a
  random length between half its step and the whole step. In polling mode the next poll after a
  rejected one waits the longer of the polling interval and the rejection wait, and polling returns
  to its interval once a poll is accepted. When a retry is accepted the client becomes ready and
  `ClientReady` is raised, so an application recovers without a restart once the cause is repaired.
  Disposing the client ends the retries.
- The first rejection in a row is reported as before: `InitializeAsync` returns at once with the
  client not ready and logs EventId 8 `InitializationFailed`, and the transport logs an error,
  EventId 6 from the streaming transport or EventId 3 from the polling transport. The message now
  names the status and the next wait, for example 'Connection failed with status: 401. The client
  will try again in 45 seconds.', where it said the error was unrecoverable; in polling mode it
  still carries ConfigDirector's answer in parentheses. EventIds 6 and 3 are now named `Rejected`,
  where they were named `Fatal`. Each later rejection in a row logs one warning naming the next
  wait, EventId 9 `RejectedAgain` from the streaming transport or EventId 4 `RejectedAgain` from the
  polling transport, and a rejection that follows a successful connection is reported as the first
  one was. Calling `InitializeAsync` again tries at once, whatever is left of the wait, and a
  rejection of that attempt is reported as the first one was and counts as the next rejection in a
  row. The polling transport no longer logs EventId 2 `IgnoringRetry`.
- A telemetry report that ConfigDirector rejects, meaning it answers with a 4xx status other than 413
  and 429, no longer ends telemetry for the life of the client. The client now pauses telemetry for
  the wait of the same schedule, counted by the rejected reports in a row: it discards the telemetry
  it holds, collects and sends nothing during the pause, then collects again and reports at its next
  flush. The count starts over once a report is accepted. Evaluations and tracked events during a
  pause are not reported and are not counted as dropped. Each rejected report logs one warning naming
  the pause, for example 'A telemetry report was rejected with status 401. Telemetry is paused for 45
  seconds.', as EventId 2 of the telemetry collector, now named `Paused` where it was named
  `StoppedCollecting`; the telemetry reporter no longer logs its own warning for the rejection, EventId
  3 `Rejected`. A report rejected while the client is closing logs the warning without a pause, as
  EventId 4 `RejectedAfterClose`. While telemetry is paused, the error for a context with an invalid
  kind is logged once per kind for the pause, and again after it; it was logged for every evaluation
  after telemetry ended.

### Fixed

- Calling `InitializeAsync` again in polling mode no longer starts another round of polling beside
  the one already running. Before, every call added one, so a client polled once per interval for
  each call made.

## [1.11.0] - 2026-11-07

### Added

- `Details` of `TrackOptions` accepts a `DateTime` or a `DateTimeOffset`, written as
  `["endsAt"] = order.EndsAt`, in a nested `TrackedEventDetails` and through
  `TrackedEventDetailValue.FromArray` as well. Before, a date did not compile there. A date is sent
  as ISO 8601 text, such as `2026-12-01T00:00:00.0000000Z`, and counts toward the 1 KB limit as that
  text. It keeps the offset it has: a `DateTime` of `Local` kind is sent with the machine's offset,
  and one of `Unspecified` kind with none.

### Fixed

- A context without an `Id` that skips a percentage rollout is now served by the targeting rules
  after it, as it is after a conditional rule it does not match. Since 1.10.0 the skipped rollout
  ended the evaluation and the default targeting rule value was served, even when a later rule, such
  as one on the app version, matched the context. `GetValue`, `GetJsonValue<T>`, `Evaluate`,
  `EvaluateJson<T>`, watches and `GetAllConfigs` serve the later rule's value with the reason
  `EvaluationReason.FoundMatch`; `RolloutSkippedNoIdentifier` stays for a context served the default
  targeting rule value after a skipped rollout.

## [1.10.0] - 2026-11-06

### Added

- `Track(eventName, context, options)` on the client reports to ConfigDirector that something
  happened, such as a completed checkout, so ConfigDirector can show it on the live feed and count it
  for each variation of a running experiment. The new `TrackOptions` takes a `Value`, a number of any
  kind such as an amount of money, a count or a duration: an `int`, a `long`, a `float`, a `double` or
  a `decimal`, which is sent with every digit. It also takes `Details`, written like a context's
  `Traits`, whose values are strings, numbers, booleans, or nested objects and arrays. The new
  `TrackedEventValue`, `TrackedEventDetails` and `TrackedEventDetailValue` types are public. A class
  of your own that implements `IConfigDirectorClient`, such as a fake in your tests, has to add `Track`.
- An event counts for an experiment only when it is tracked for a context with an `Id`, the one the
  experiment's config was evaluated for. Without a context, or for a context without an `Id`, the
  event is still reported. The `Id` of a context marked `Anonymous` is not sent. A context with an
  invalid kind is logged as it is for an evaluation, and the event is sent without a context.
- Tracked events are sent with the next telemetry batch, at most 1,000 per batch; events beyond that
  are not reported. An event whose name does not have 1 to 150 characters is not reported. Details
  with more than 20 top-level keys or larger than 1 KB as JSON, and a `Value` that is not a finite
  number, are left out and the event is still reported. A number inside `Details` that is not finite
  is sent as null. Each of these logs one warning per telemetry batch, except the null. `Track` never
  throws, and does nothing in `ConnectionMode.Offline` or once the client is disposed. An event that
  cannot be read, because another thread changed its details during the call, is not reported, and a
  warning is logged.
- `Evaluate(configKey, defaultValue, context)` on the client, with one overload for each `GetValue`
  overload, reads a config as `GetValue` does and returns the `ConfigEvaluation`: the value, the
  reason it was served, its value ID and its variation. `EvaluateJson<T>` does the same for
  `GetJsonValue<T>`, with the same trimming annotations. `Value` is an `object` holding the type of
  the in-code default value. Like every read, they raise `ConfigEvaluated` and are counted in
  telemetry. A class of your own that implements `IConfigDirectorClient`, such as a fake in your
  tests, has to add them.
- `ConfigEvaluation.Variation` and the new `Variation` type: the `Id` and `Name` of the variation that
  was served. It is null when the config has no variations or the in-code default value is returned,
  and an unnamed variation has a null `Name`. `ConfigEvaluated` carries it too.
- `ConfigState.Variation`, `RuleId` and `ShareId` on each `GetAllConfigs` entry: the variation served
  when the config has variations, and the rule and share of the percentage rollout that served the
  value. State you serialize for a client SDK carries them too.
- The evaluation counts the SDK sends to ConfigDirector now say which variation was served, and which
  percentage rollout and share served it, so ConfigDirector can count the contexts each variation of
  an experiment reached.

### Changed

- A context without an `Id` now skips percentage rollouts. `GetValue`, `GetJsonValue<T>`, `Evaluate`,
  `EvaluateJson<T>`, watches and `GetAllConfigs` serve it the default targeting rule value, and the
  targeting rules after the rollout are not tried. This includes a call without a context and a
  context ignored for an invalid kind. `Evaluate` and `ConfigEvaluated` report it with the new reason
  `EvaluationReason.RolloutSkippedNoIdentifier` and `IsDefault` false. Before, every context without
  an `Id` was served the rollout's first share wider than 0%. Give an anonymous context a stable `Id`,
  such as a session or device ID, to keep it in a rollout. A rule that serves a single value still
  applies to a context without an `Id`.
- Telemetry reports now write text outside ASCII, and the characters `+`, `<`, `>`, `&` and `'`, as
  they are rather than as escape sequences, so they are smaller. Emoji stay escaped everywhere but in
  a tracked event's details.

### Fixed

- A telemetry report larger than ConfigDirector accepts is now discarded with a warning, and the next
  report is still sent. Before, the SDK stopped sending telemetry until the application restarted.
- Disposing the client now lets a telemetry report already being sent finish, which takes at most 5
  seconds if ConfigDirector is not answering. Before, it was cut off and what it held could be lost.

## [1.9.0] - 2026-10-22

### Added

- Offline mode. `ConnectionMode.Offline` runs a client that never connects to ConfigDirector and
  sends nothing, for example in UI tests that pin every flag to a known value. It serves the values
  in a JSON file whose path is given in `ConnectionOptions.File`, resolved against the working
  directory, or the values given in code in `ConnectionOptions.Values`. With neither, the client is
  ready at once and every config returns its in-code default value with
  `EvaluationReason.ConfigStateMissing`. An empty or whitespace `File` counts as no file, so an empty
  environment variable behind it changes nothing in any mode.
  - Each value takes its config type from the value itself. In the file, `true` or `false` is a
    boolean, a whole number that fits in a `long`, such as `20` or `20.0`, an integer, any other
    number a float, a string a string, and an object or array JSON. Inline values follow the test
    client's rule: a `bool`; an `sbyte`, `byte`, `short`, `ushort`, `int`, `uint` or `long`; a
    `float`, `double` or `decimal`; a `string`; or a dictionary with string keys, a list, or a
    `JsonElement` or `JsonNode` holding an object or an array.
  - Every context receives the same value, with `EvaluationReason.FoundMatch` and no value id, and
    a value read as another type returns the in-code default value, as it does against
    ConfigDirector. `GetAllConfigs` returns the offline values.
  - `InitializeAsync` completes once the values are loaded, and `ClientReady` is raised once. A
    watch registered before it is called with the loaded value, and again only when
    `InitializeAsync` is called again, which loads the values, and reads the file, once more.
  - `Timeout`, `PollingInterval`, `Url` and the telemetry options have no effect. One that is
    invalid, such as a relative `Url`, still throws when it is assigned, as in every mode.
- `new ConfigDirectorClient(ConfigDirectorClientOptions)` builds a client without a server SDK key,
  which only offline mode allows. In offline mode, `new ConfigDirectorClient(string?,
  ConfigDirectorClientOptions?)` also accepts a null, empty or whitespace key, and ignores any key.
- `ConfigDirectorInitializationException`, which `InitializeAsync` throws when the offline values
  cannot be loaded: the file is missing, unreadable, not JSON or not a JSON object; a value is
  null, of a type the client cannot serve, or not a finite number; both `File` and `Values` are
  given; or either is given while the mode is `Streaming` or `Polling`, in which case the client
  never connects. A client that has not loaded values yet stays not ready, and one that has keeps
  serving them. `InitializeAsync` still never throws for a connection that fails.

### Changed

- `new ConfigDirectorClient(null)` no longer compiles, because `null` now matches both
  one-argument constructors. `new ConfigDirectorClient((string?)null)` throws
  `ArgumentNullException` as before.

## [1.8.0] - 2026-10-14

### Added

- `Context.Kind`, the kind of entity a context describes, such as `user`, `device` or `tenant`. Null
  means `user`, so existing code is unaffected. A kind has 1 to 64 characters, each a lowercase
  ASCII letter, a digit, `-` or `_`, and is used exactly as written. Setting any other kind never
  throws.
  - Targeting rules and segments can test a context's kind with a `kind` condition. ConfigDirector
    sends `kind` conditions only to SDK versions that evaluate them, and older versions receive
    rules simplified as if every context were a `user`.
  - A percentage rollout buckets a context of another kind by its identifier, the config and its
    kind, so user `42` and device `42` can land in different buckets. A `user` context keeps the
    bucket it had before, whether its kind is set or omitted.
  - Telemetry reports a context per kind and identifier, so user `42` and device `42` are two
    contexts in the dashboard.
- A context with an invalid kind is disregarded instead of evaluated. `GetValue`, `GetJsonValue`,
  watches and `GetAllConfigs` return what they return without a context, with the same
  `EvaluationReason`, and `ConfigEvaluatedEventArgs.Evaluation.Context` is null.
  - The client logs it at `LogLevel.Error`. EventId 9 `InvalidContextKind` names the kind, cut to
    128 characters, once per telemetry flush interval for each of up to 20 distinct kinds. Then
    EventId 10 `InvalidContextKindsNotLogged` says once that further kinds in that interval are not
    logged individually.
  - When telemetry is not being collected, after a fatal telemetry rejection or once the client is
    closed, every such evaluation logs EventId 9.
  - Telemetry counts every such evaluation, without the context's identifier, name or traits.

### Fixed

- A conditional rule that serves a percentage rollout now serves it to the contexts that match its
  conditions. Before, every release skipped such a rule even when all of its conditions matched,
  and served the next rule or the default targeting rule value instead.

## [1.7.1] - 2026-10-05

### Fixed

- A segment change now reaches watches. When an update from the server carries a segment, the
  watches of every config whose targeting rules use that segment are called with the newly
  evaluated value, and `ConfigsUpdatedEventArgs.Keys` lists those configs beside the configs the
  update carried. Before, editing a segment or one of its environment overrides changed the values
  served without calling any watch, and `ConfigsUpdated` reported no keys.

## [1.7.0] - 2026-10-05

### Added

- Targeting rules can now use segments. The SDK reads the `segments` section of the server payload
  and evaluates segment conditions (`in` / `not in` a segment) locally, combined by AND with the
  rule's other conditions as every condition already is. Segments received in a full update
  replace the ones held, and a delta adds to them. ConfigDirector only sends rules with segment
  conditions to SDK versions that evaluate them, so upgrading is what makes rules that use segments
  apply to this application.

## [1.6.0] - 2026-10-01

### Added

- An internal in-memory connection, `ConfigDirector.Transport.InMemoryConnection`, that builds a real
  client over an in-memory transport with telemetry switched off, for the
  `ConfigDirector.ServerSdk.Testing` package, which reaches it through `InternalsVisibleTo` and is
  released with the SDK at the same version.
- `ConfigsUpdatedEventArgs.RemovedKeys`: the keys a full update no longer carried, sorted, so a
  handler can tell a config that was removed from one that was updated. `Keys` still lists only the
  keys the update carried.

### Fixed

- Calling `InitializeAsync` again on a streaming client replaces the previous connection instead of
  starting a second read loop and heartbeat beside it, and waits for the new connection's first
  config state. After a fatal connection error, such as a rejected SDK key, a later `InitializeAsync`
  connects again instead of failing at once with the earlier error.
- A watch on a config that a full update no longer carries is now called with its default value.
  Before, the config silently stopped being served and the watch kept its last value.

### Changed

- `ConnectionOptions.PollingInterval` no longer throws for a value below the minimum. The default
  stays 5 minutes (`ConnectionOptions.DefaultPollingInterval`) and the minimum stays 1 minute
  (`ConnectionOptions.MinPollingInterval`), but a shorter interval, zero and negative included,
  is now kept on the options as written and raised to the minimum when the client is built, with
  one warning logged through the client's logger. In `ConnectionMode.Streaming` the interval has
  no effect and nothing is logged.

## [1.5.1] - 2026-09-26

### Fixed

- The telemetry report now carries the application name and version given in `Metadata`, as the
  config requests already did, so the dashboard can show activity graphs per app.

## [1.5.0] - 2026-09-25

### Added

- `EvaluationReason.TypeMismatch`, reported when a config holds a type the default did not ask
  for. It is spelled `type-mismatch` on the wire, as the other SDKs already spell it.

### Changed

- A boolean, integer, or float config requested as a `string` now evaluates to the default value
  with the `TypeMismatch` reason, instead of the value's text with `FoundMatch`. Reading a JSON
  config as a `string` still returns its raw document.

## [1.4.0] - 2026-09-23

### Fixed

- The rules evaluator now ANDs multiple conditions in a conditional rule, rather than evaluating them as an OR.

## [1.3.0] - 2026-09-22

### Changed

- A wrapper built on this SDK, such as an OpenFeature provider, can now identify itself to
  ConfigDirector under its own SDK name and version rather than as `dotnet-server-sdk`. The
  identity is internal to the SDK and only assemblies it names can supply one, so the public API
  offers no way for an application to claim an arbitrary identity. Nothing changes for an
  application using the SDK directly.

### Fixed

- HTTP 429 response codes from the SDK server are no longer treated as a fatal error. These need to be handled as transient errors so the client continues to retry and reconnects once the rate limit is cleared.

## [1.2.0] - 2026-09-05

### Changed

- `ConnectionOptions.PollingInterval` now defaults to 5 minutes rather than 60 seconds, and
  rejects anything shorter than 1 minute. Both bounds are published as
  `ConnectionOptions.DefaultPollingInterval` and `ConnectionOptions.MinPollingInterval`. An
  application that set a shorter interval will now get an `ArgumentOutOfRangeException` where it
  is assigned, including when bound from configuration.

## [1.1.0] - 2026-08-28

### Added

- `ConfigDirectorClientOptions.Connection` and `Telemetry` can now be assigned as well as populated
  in place, so a caller holding a `ConnectionOptions` or `TelemetryOptions` of its own -- one bound
  from configuration, say -- can hand it over whole rather than copying it property by property.
  Assigning null throws, as it does for `LoggerFactory`, and populating them in place is unchanged.
- The package is trim and native AOT safe. `IsAotCompatible` is set for `net8.0`, telemetry
  serializes through a source-generated `System.Text.Json` context, and a native AOT sample is
  published and run by CI to keep it that way.

### Changed

- `GetJsonValue<T>` and `WatchJson<T>` are annotated `RequiresUnreferencedCode` and
  `RequiresDynamicCode`. They bind a config to a type of your own, which reads that type
  reflectively; a trimmed or AOT application now gets a warning at the call site instead of a
  failure at runtime. Read the config as `JsonElement` to stay fully AOT safe. Nothing else in the
  public API is affected, and no behaviour changes for an untrimmed application.
- Reading a JSON config as `JsonElement` parses with `JsonDocument` rather than the serializer.

## [1.0.0] - 2026-08-27

Initial release. Targets `net8.0` and `netstandard2.0`.

### Added

- `ConfigDirectorClient`, a thread-safe client meant to live for the lifetime of the process. It
  holds config state in memory and evaluates targeting rules locally, so reading a config is an
  in-process lookup rather than a network call.
- `InitializeAsync` connects and waits for the first config state. It does not throw when
  ConfigDirector cannot be reached: the application still starts, `IsReady` says whether config
  state arrived, and every config resolves to the default the calling code supplied.
- One `GetValue` overload per type the SDK can read — `bool`, `int`, `long`, `double`, `float`,
  `decimal`, `string` and `JsonElement`. The default you pass decides both the fallback and the
  type the value is parsed as; a value that will not read as that type gives you the default back.
- `GetJsonValue<T>` binds a JSON config to a type of your own.
- `GetAllConfigs` evaluates every config at once, unparsed — the shape a client SDK hydrates from.
- `Watch` and `WatchJson<T>` observe a config, with `Unwatch` and `UnwatchAll` to stop.
- `ClientReady`, `ConfigsUpdated` and `ConfigEvaluated` events. A handler that throws costs neither
  the caller nor the handlers after it.
- Three connection modes on `ConnectionOptions.Mode`: `Streaming` (the default, which holds a
  connection open for updates and reconnects on its own), `Polling`, and `OneTime`.
- `Context` carries `Id`, `Name`, `Anonymous` and arbitrary traits, including array traits, for
  targeting rules to match on.
- Telemetry reporting of which configs were evaluated, what they returned and the contexts they
  were evaluated against, batched on an interval and flushed on dispose. `TelemetryOptions` tunes
  the flush interval and queue size.
- `ConfigDirectorClientOptions` for `Metadata` (`AppName`, `AppVersion`), `LoggerFactory`,
  `Connection` (mode, polling interval, request timeout, base URL) and `Telemetry`.
- `IDisposable` and `IAsyncDisposable`. Disposing closes the connection and sends whatever
  telemetry is queued.
- Source Link, deterministic builds, and a symbol package.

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
[1.5.1]: https://github.com/ConfigDirector/dotnet-sdks/compare/ConfigDirector.ServerSdk-v1.5.0...ConfigDirector.ServerSdk-v1.5.1
[1.5.0]: https://github.com/ConfigDirector/dotnet-sdks/compare/ConfigDirector.ServerSdk-v1.4.0...ConfigDirector.ServerSdk-v1.5.0
[1.4.0]: https://github.com/ConfigDirector/dotnet-sdks/compare/ConfigDirector.ServerSdk-v1.3.0...ConfigDirector.ServerSdk-v1.4.0
[1.3.0]: https://github.com/ConfigDirector/dotnet-sdks/compare/ConfigDirector.ServerSdk-v1.2.0...ConfigDirector.ServerSdk-v1.3.0
[1.2.0]: https://github.com/ConfigDirector/dotnet-sdks/compare/ConfigDirector.ServerSdk-v1.1.0...ConfigDirector.ServerSdk-v1.2.0
[1.1.0]: https://github.com/ConfigDirector/dotnet-sdks/compare/v1.0.0...ConfigDirector.ServerSdk-v1.1.0
[1.0.0]: https://github.com/ConfigDirector/dotnet-sdks/releases/tag/v1.0.0
