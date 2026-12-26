using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using ConfigDirector.Evaluation;
using ConfigDirector.Telemetry;
using ConfigDirector.Transport;
using ConfigDirector.Value;
using Microsoft.Extensions.Logging;

namespace ConfigDirector;

/// <summary>
/// The default <see cref="IConfigDirectorClient"/>.
/// </summary>
/// <remarks>
/// <code>
/// await using var client = new ConfigDirectorClient(serverSdkKey);
/// await client.InitializeAsync();
///
/// var enabled = client.GetValue("temporary-feature-flag", false, new Context { Id = "user-1" });
/// </code>
/// </remarks>
public sealed class ConfigDirectorClient : IConfigDirectorClient
{
    private static readonly IReadOnlyDictionary<string, ConfigState> EmptyState =
        new Dictionary<string, ConfigState>(StringComparer.Ordinal);

    private static readonly TrackOptions NoTrackOptions = new();

    private static readonly ServedDefinitions NoServedDefinitions =
        new(ConfigEvaluator.NoConfigs, ConfigEvaluator.NoSegments, ConfigEvaluator.NoConfigs);

    private readonly object _watchLock = new();
    private readonly Dictionary<string, List<Watcher>> _watchers = new(StringComparer.Ordinal);
    private readonly ILogger<ConfigDirectorClient> _logger;
    private readonly Metadata? _metadata;
    private readonly TimeSpan _timeout;
    private readonly ConfigEvaluator _evaluator;
    private readonly ITransport _transport;
    private readonly ITelemetryCollector _telemetry;
    private readonly ConnectionPlan _plan;

    // Null until the first bundle arrives, which is what separates "not ready" from "ready but the
    // server does not know this key". Only ever swapped, never edited in place, so a read on the
    // path every GetValue takes is a volatile read and a lookup.
    private volatile ServedDefinitions? _servedDefinitions;
    private volatile bool _closed;
    private int _closing;

    /// <summary>
    /// Builds a client that has not connected yet.
    /// </summary>
    /// <param name="serverSdkKey">
    /// A secret; do not commit it to source control. May be null or empty only in
    /// <see cref="ConnectionMode.Offline"/>, which ignores it.
    /// </param>
    /// <param name="options">The settings to build with, or null for the defaults.</param>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="serverSdkKey"/> is null and the connection mode is not <see cref="ConnectionMode.Offline"/>.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="serverSdkKey"/> is empty or whitespace and the connection mode is not
    /// <see cref="ConnectionMode.Offline"/>.
    /// </exception>
    public ConfigDirectorClient(string? serverSdkKey, ConfigDirectorClientOptions? options = null)
        : this(serverSdkKey, options, SdkIdentity.ServerSdk)
    {
    }

    /// <summary>
    /// Builds a client without a server SDK key, which only <see cref="ConnectionMode.Offline"/>
    /// allows.
    /// </summary>
    /// <remarks>
    /// <code>
    /// await using var client = new ConfigDirectorClient(new ConfigDirectorClientOptions
    /// {
    ///     Connection = { Mode = ConnectionMode.Offline, File = "./flags/new-checkout-on.json" },
    /// });
    /// await client.InitializeAsync();
    /// </code>
    /// </remarks>
    /// <param name="options">The settings to build with.</param>
    /// <exception cref="ArgumentNullException">
    /// The connection mode in <paramref name="options"/> is not <see cref="ConnectionMode.Offline"/>,
    /// so a server SDK key is required.
    /// </exception>
    public ConfigDirectorClient(ConfigDirectorClientOptions options)
        : this(null, options, SdkIdentity.ServerSdk)
    {
    }

    internal ConfigDirectorClient(string? serverSdkKey, ConfigDirectorClientOptions? options, SdkIdentity identity)
        : this(serverSdkKey, options, identity, TransportFactory.Create)
    {
    }

    internal ConfigDirectorClient(
        string? serverSdkKey,
        ConfigDirectorClientOptions? options,
        SdkIdentity identity,
        Func<LiveConnectionMode, TransportOptions, ITransport> buildTransport)
        : this(serverSdkKey, options, identity, buildTransport, telemetryOptions => new TelemetryCollector(telemetryOptions))
    {
    }

    internal ConfigDirectorClient(
        string? serverSdkKey,
        ConfigDirectorClientOptions? options,
        SdkIdentity identity,
        Func<LiveConnectionMode, TransportOptions, ITransport> buildTransport,
        Func<TelemetryCollectorOptions, ITelemetryCollector> buildTelemetry)
    {
        if (identity is null)
        {
            throw new ArgumentNullException(nameof(identity));
        }

        var settings = options ?? new ConfigDirectorClientOptions();
        _plan = ConnectionPlan.Of(serverSdkKey, settings.Connection);
        _logger = settings.LoggerFactory.CreateLogger<ConfigDirectorClient>();
        _metadata = settings.Metadata;
        _timeout = settings.Connection.Timeout;
        _evaluator = new ConfigEvaluator(settings.LoggerFactory.CreateLogger<ConfigEvaluator>());

        (_telemetry, _transport) = _plan switch
        {
            ConnectionPlan.Connect connect => LiveConnection(connect, settings, identity, buildTransport, buildTelemetry),
            ConnectionPlan.StayOffline offline => (DiscardingTelemetryCollector.Instance, new OfflineTransport(offline.Source, OnBundle)),
            _ => throw new InvalidOperationException("The connection plan is not one the client knows."),
        };
    }

    /// <inheritdoc/>
    public event EventHandler<ClientReadyEventArgs>? ClientReady;

    /// <inheritdoc/>
    public event EventHandler<ConfigsUpdatedEventArgs>? ConfigsUpdated;

    /// <inheritdoc/>
    public event EventHandler<ConfigEvaluatedEventArgs>? ConfigEvaluated;

    /// <inheritdoc/>
    public bool IsReady => CurrentDefinitions is not null;

    /// <inheritdoc/>
    public bool IsClosed => _closed;

    // Disposal is what makes config state unreachable, so every reader goes through here rather
    // than through the field: a bundle still in flight when the client closes cannot bring it back.
    private ServedDefinitions? CurrentDefinitions => _closed ? null : _servedDefinitions;

    /// <inheritdoc/>
    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfClosed();

        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        attempt.CancelAfter(_timeout);

        try
        {
            await _transport.ConnectAsync(attempt.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            Log.InitializationTimedOut(_logger, _timeout, null);
        }
        catch (Exception error) when (error is not OperationCanceledException and not ConfigDirectorInitializationException)
        {
            // Reported through IsReady rather than by throwing. An application that cannot reach
            // ConfigDirector should still start and serve its defaults, and every SDK that fronts
            // this service behaves the same way.
            Log.InitializationFailed(_logger, error);
        }
    }

    /// <inheritdoc/>
    public int GetValue(string configKey, int defaultValue, Context? context = null)
        => Read(configKey, defaultValue, context, ValueParser.Parse).Value;

    /// <inheritdoc/>
    public long GetValue(string configKey, long defaultValue, Context? context = null)
        => Read(configKey, defaultValue, context, ValueParser.Parse).Value;

    /// <inheritdoc/>
    public double GetValue(string configKey, double defaultValue, Context? context = null)
        => Read(configKey, defaultValue, context, ValueParser.Parse).Value;

    /// <inheritdoc/>
    public float GetValue(string configKey, float defaultValue, Context? context = null)
        => Read(configKey, defaultValue, context, ValueParser.Parse).Value;

    /// <inheritdoc/>
    public decimal GetValue(string configKey, decimal defaultValue, Context? context = null)
        => Read(configKey, defaultValue, context, ValueParser.Parse).Value;

    /// <inheritdoc/>
    public bool GetValue(string configKey, bool defaultValue, Context? context = null)
        => Read(configKey, defaultValue, context, ValueParser.Parse).Value;

    /// <inheritdoc/>
    public string GetValue(string configKey, string defaultValue, Context? context = null)
        => Read(configKey, defaultValue, context, ValueParser.Parse).Value;

    /// <inheritdoc/>
    public JsonElement GetValue(string configKey, JsonElement defaultValue, Context? context = null)
        => Read(configKey, defaultValue, context, ValueParser.Parse).Value;

    /// <inheritdoc/>
    [RequiresUnreferencedCode(Reflective.BindingNeedsReflection)]
    [RequiresDynamicCode(Reflective.BindingNeedsReflection)]
    public T GetJsonValue<T>(string configKey, T defaultValue, Context? context = null)
        where T : notnull =>
        Read(configKey, defaultValue, context, ValueParser.Bind).Value;

    /// <inheritdoc/>
    public ConfigEvaluation Evaluate(string configKey, int defaultValue, Context? context = null)
        => Read(configKey, defaultValue, context, ValueParser.Parse).ToConfigEvaluation();

    /// <inheritdoc/>
    public ConfigEvaluation Evaluate(string configKey, long defaultValue, Context? context = null)
        => Read(configKey, defaultValue, context, ValueParser.Parse).ToConfigEvaluation();

    /// <inheritdoc/>
    public ConfigEvaluation Evaluate(string configKey, double defaultValue, Context? context = null)
        => Read(configKey, defaultValue, context, ValueParser.Parse).ToConfigEvaluation();

    /// <inheritdoc/>
    public ConfigEvaluation Evaluate(string configKey, float defaultValue, Context? context = null)
        => Read(configKey, defaultValue, context, ValueParser.Parse).ToConfigEvaluation();

    /// <inheritdoc/>
    public ConfigEvaluation Evaluate(string configKey, decimal defaultValue, Context? context = null)
        => Read(configKey, defaultValue, context, ValueParser.Parse).ToConfigEvaluation();

    /// <inheritdoc/>
    public ConfigEvaluation Evaluate(string configKey, bool defaultValue, Context? context = null)
        => Read(configKey, defaultValue, context, ValueParser.Parse).ToConfigEvaluation();

    /// <inheritdoc/>
    public ConfigEvaluation Evaluate(string configKey, string defaultValue, Context? context = null)
        => Read(configKey, defaultValue, context, ValueParser.Parse).ToConfigEvaluation();

    /// <inheritdoc/>
    public ConfigEvaluation Evaluate(string configKey, JsonElement defaultValue, Context? context = null)
        => Read(configKey, defaultValue, context, ValueParser.Parse).ToConfigEvaluation();

    /// <inheritdoc/>
    [RequiresUnreferencedCode(Reflective.BindingNeedsReflection)]
    [RequiresDynamicCode(Reflective.BindingNeedsReflection)]
    public ConfigEvaluation EvaluateJson<T>(string configKey, T defaultValue, Context? context = null)
        where T : notnull =>
        Read(configKey, defaultValue, context, ValueParser.Bind).ToConfigEvaluation();

    internal ConfigEvaluation EvaluateShapedLikeInCodeDefaultValue(string configKey, JsonElement defaultValue, Context? context)
        => Read(configKey, defaultValue, context, ValueParser.ParseElementShapedLikeInCodeDefaultValue).ToConfigEvaluation();

    private TypedEvaluation<T> Read<T>(string configKey, T defaultValue, Context? context, ValueReader<T> parse)
    {
        ValidateKey(configKey);
        if (defaultValue is null)
        {
            throw new ArgumentNullException(nameof(defaultValue));
        }

        return EvaluateDefinition(configKey, defaultValue, Admit(context), parse, CurrentDefinitions ?? NoServedDefinitions);
    }

    private TypedEvaluation<T> EvaluateDefinition<T>(
        string configKey,
        T defaultValue,
        Context? context,
        ValueReader<T> parse,
        ServedDefinitions servedDefinitions)
    {
        if (!servedDefinitions.Configs.TryGetValue(configKey, out var definition))
        {
            Log.NoConfigState(_logger, configKey, null);
            var reason = IsReady ? EvaluationReason.ConfigStateMissing : EvaluationReason.ClientNotReady;
            var inCodeDefaultEvaluation = new TypedEvaluation<T>(configKey, defaultValue, true, reason, null, null, null, null, context);
            Report(inCodeDefaultEvaluation, defaultValue, null);
            return inCodeDefaultEvaluation;
        }

        var servedConfig = _evaluator.EvaluateWithReason(
            definition, context, _metadata, servedDefinitions.Segments, servedDefinitions.ConfigsById);
        var result = parse(servedConfig.State, defaultValue);
        var evaluation = new TypedEvaluation<T>(
            configKey,
            result.Value,
            result.UsedDefault,
            result.UsedDefault ? result.Reason : servedConfig.Reason,
            result.ValueId,
            result.Variation,
            result.RuleId,
            result.ShareId,
            context);
        Report(evaluation, defaultValue, servedConfig.State.Type);
        return evaluation;
    }

    private Context? Admit(Context? context)
    {
        if (context?.Kind is not { } kind || ContextKinds.IsValid(kind))
        {
            return context;
        }

        var sample = ContextKinds.Sample(kind);
        switch (_telemetry.RecordInvalidContext(sample))
        {
            case InvalidContextLogging.LogKind:
                Log.InvalidContextKind(_logger, sample, null);
                break;
            case InvalidContextLogging.LogSampleLimitReached:
                Log.InvalidContextKindsNotLogged(_logger, null);
                break;
        }

        return null;
    }

    // Generic all the way through, so nothing is boxed for an evaluation nobody is listening to.
    private void Report<T>(TypedEvaluation<T> evaluation, T defaultValue, ConfigType? configType)
    {
        _telemetry.Record(
            evaluation.Key,
            defaultValue,
            evaluation.Value,
            evaluation.IsDefault,
            evaluation.Reason,
            evaluation.Context,
            configType,
            evaluation.ValueId,
            evaluation.Variation?.Id,
            evaluation.RuleId,
            evaluation.ShareId);

        var handlers = ConfigEvaluated;
        if (handlers is null)
        {
            return;
        }

        Raise(handlers, new ConfigEvaluatedEventArgs(evaluation.ToConfigEvaluation()), nameof(ConfigEvaluated));
    }

    /// <inheritdoc/>
    public void Track(string eventName, Context? context = null, TrackOptions? options = null)
    {
        if (_closed || _plan is ConnectionPlan.StayOffline)
        {
            return;
        }

        try
        {
            _telemetry.RecordTrackedEvent(
                TrackedEventAdmission.Of(eventName, Admit(context), options ?? NoTrackOptions, DateTimeOffset.UtcNow));
        }
        catch (Exception error)
        {
            Log.TrackedEventNotRead(_logger, error);
        }
    }

    /// <inheritdoc/>
    public IReadOnlyDictionary<string, ConfigState> GetAllConfigs(
        Context? context = null,
        IEnumerable<string>? configKeys = null)
    {
        var admitted = Admit(context);
        var servedDefinitions = CurrentDefinitions;
        var configs = servedDefinitions?.Configs;
        if (configs is null)
        {
            return EmptyState;
        }

        // A set, so filtering stays linear in the number of configs rather than scanning the
        // requested keys once per config. Walking the definitions rather than the request also
        // collapses a key asked for twice.
        var requested = configKeys is null
            ? null
            : new HashSet<string>(configKeys, StringComparer.Ordinal);

        var configStates = new Dictionary<string, ConfigState>(StringComparer.Ordinal);
        foreach (var entry in configs)
        {
            if (requested is null || requested.Contains(entry.Key))
            {
                configStates[entry.Key] = _evaluator.Evaluate(
                    entry.Value, admitted, _metadata, servedDefinitions!.Segments, servedDefinitions.ConfigsById);
            }
        }

        return configStates;
    }

    /// <inheritdoc/>
    public IDisposable Watch(string configKey, int defaultValue, Action<int> onChange, Context? context = null)
        => Observe(configKey, defaultValue, onChange, context, ValueParser.Parse);

    /// <inheritdoc/>
    public IDisposable Watch(string configKey, long defaultValue, Action<long> onChange, Context? context = null)
        => Observe(configKey, defaultValue, onChange, context, ValueParser.Parse);

    /// <inheritdoc/>
    public IDisposable Watch(string configKey, double defaultValue, Action<double> onChange, Context? context = null)
        => Observe(configKey, defaultValue, onChange, context, ValueParser.Parse);

    /// <inheritdoc/>
    public IDisposable Watch(string configKey, float defaultValue, Action<float> onChange, Context? context = null)
        => Observe(configKey, defaultValue, onChange, context, ValueParser.Parse);

    /// <inheritdoc/>
    public IDisposable Watch(string configKey, decimal defaultValue, Action<decimal> onChange, Context? context = null)
        => Observe(configKey, defaultValue, onChange, context, ValueParser.Parse);

    /// <inheritdoc/>
    public IDisposable Watch(string configKey, bool defaultValue, Action<bool> onChange, Context? context = null)
        => Observe(configKey, defaultValue, onChange, context, ValueParser.Parse);

    /// <inheritdoc/>
    public IDisposable Watch(string configKey, string defaultValue, Action<string> onChange, Context? context = null)
        => Observe(configKey, defaultValue, onChange, context, ValueParser.Parse);

    /// <inheritdoc/>
    public IDisposable Watch(string configKey, JsonElement defaultValue, Action<JsonElement> onChange, Context? context = null)
        => Observe(configKey, defaultValue, onChange, context, ValueParser.Parse);

    /// <inheritdoc/>
    [RequiresUnreferencedCode(Reflective.BindingNeedsReflection)]
    [RequiresDynamicCode(Reflective.BindingNeedsReflection)]
    public IDisposable WatchJson<T>(string configKey, T defaultValue, Action<T> onChange, Context? context = null)
        where T : notnull =>
        Observe(configKey, defaultValue, onChange, context, ValueParser.Bind);

    private Cancellation Observe<T>(
        string configKey,
        T defaultValue,
        Action<T> onChange,
        Context? context,
        ValueReader<T> parse)
    {
        ValidateKey(configKey);
        if (defaultValue is null)
        {
            throw new ArgumentNullException(nameof(defaultValue));
        }

        if (onChange is null)
        {
            throw new ArgumentNullException(nameof(onChange));
        }

        var watcher = new Watcher(servedDefinitions =>
            onChange(EvaluateDefinition(configKey, defaultValue, Admit(context), parse, servedDefinitions).Value));

        lock (_watchLock)
        {
            if (!_watchers.TryGetValue(configKey, out var entries))
            {
                entries = [];
                _watchers[configKey] = entries;
            }

            entries.Add(watcher);
        }

        return new Cancellation(() => Remove(configKey, watcher));
    }

    /// <inheritdoc/>
    public void Unwatch(string configKey)
    {
        ValidateKey(configKey);
        lock (_watchLock)
        {
            _watchers.Remove(configKey);
        }
    }

    /// <inheritdoc/>
    public void UnwatchAll()
    {
        lock (_watchLock)
        {
            _watchers.Clear();
        }
    }

    /// <summary>
    /// Closes the connection, and cancels every watch and handler. Disposing twice is harmless.
    /// </summary>
    public void Dispose()
    {
        if (Close())
        {
            ReleaseAsync().AsTask().GetAwaiter().GetResult();
        }
    }

    /// <summary>
    /// Closes the connection. Disposing twice is harmless.
    /// </summary>
    /// <returns>A task that completes once the connection has been released.</returns>
    public async ValueTask DisposeAsync()
    {
        if (Close())
        {
            await ReleaseAsync().ConfigureAwait(false);
        }
    }

    // Shared by both disposal paths: a container that disposes synchronously has to release the
    // same things, telemetry's final report included.
    private async ValueTask ReleaseAsync()
    {
        await _transport.DisposeAsync().ConfigureAwait(false);

        // Last, so that everything the application evaluated on its way down is reported.
        await _telemetry.DisposeAsync().ConfigureAwait(false);
    }

    private bool Close()
    {
        // Checking the flag and setting it has to be one step: two callers racing to dispose would
        // otherwise both get through and tear the same connection down twice.
        if (Interlocked.Exchange(ref _closing, 1) == 1)
        {
            return false;
        }

        _closed = true;
        _servedDefinitions = null;
        UnwatchAll();
        ClientReady = null;
        ConfigsUpdated = null;
        ConfigEvaluated = null;
        Log.Closed(_logger, null);
        return true;
    }

    private void OnBundle(ConfigBundle bundle)
    {
        if (_closed)
        {
            return;
        }

        var current = _servedDefinitions;
        var firstBundle = current is null;

        // A delta carries only what changed, so it is merged into what is already held. A full
        // bundle is the entire config state and replaces it, which is also how a config that was
        // deleted stops being served.
        var isDelta = bundle.Kind == BundleKind.Delta && current is not null;
        var servedConfigs = isDelta ? Merge(current!.Configs, bundle.Configs) : bundle.Configs;
        var servedSegments = isDelta ? Merge(current!.Segments, bundle.Segments) : bundle.Segments;
        var servedDefinitions = new ServedDefinitions(
            servedConfigs,
            servedSegments,
            NewestConfigsById(current?.ConfigsById, servedConfigs, bundle.Configs));
        _servedDefinitions = servedDefinitions;
        var removedKeys = isDelta || current is null ? [] : KeysAbsentFrom(current.Configs, bundle.Configs);
        var keys = KeysUpdatedBy(bundle, servedDefinitions.Configs, current?.Configs);

        Log.ConfigStateUpdated(_logger, keys.Length, removedKeys.Length, null);

        Raise(ConfigsUpdated, new ConfigsUpdatedEventArgs(keys, removedKeys), nameof(ConfigsUpdated));
        NotifyWatchers(keys, removedKeys, servedDefinitions);

        if (firstBundle)
        {
            Raise(ClientReady, new ClientReadyEventArgs(), nameof(ClientReady));
        }
    }

    private static Dictionary<string, T> Merge<T>(
        IReadOnlyDictionary<string, T> current,
        IReadOnlyDictionary<string, T> update)
    {
        // Copied rather than edited in place, so a reader already walking the config state is not
        // overtaken by an update landing underneath it.
        var merged = new Dictionary<string, T>(current.Count + update.Count, StringComparer.Ordinal);
        foreach (var entry in current)
        {
            merged[entry.Key] = entry.Value;
        }

        foreach (var entry in update)
        {
            merged[entry.Key] = entry.Value;
        }

        return merged;
    }

    private static Dictionary<string, Config> NewestConfigsById(
        IReadOnlyDictionary<string, Config>? previousConfigsById,
        IReadOnlyDictionary<string, Config> servedConfigs,
        IReadOnlyDictionary<string, Config> receivedConfigs)
    {
        var newestConfigsById = new Dictionary<string, Config>(servedConfigs.Count, StringComparer.Ordinal);
        foreach (var config in servedConfigs.Values)
        {
            if (previousConfigsById is not null
                && previousConfigsById.TryGetValue(config.Id, out var previouslyNewestConfig))
            {
                newestConfigsById[config.Id] = previouslyNewestConfig;
            }
        }

        foreach (var config in receivedConfigs.Values)
        {
            newestConfigsById[config.Id] = config;
        }

        return newestConfigsById;
    }

    private static string[] KeysAbsentFrom(
        IReadOnlyDictionary<string, Config> previous,
        IReadOnlyDictionary<string, Config> updated) =>
        previous.Keys
            .Where(key => !updated.ContainsKey(key))
            .OrderBy(key => key, StringComparer.Ordinal)
            .ToArray();

    private static string[] KeysUpdatedBy(
        ConfigBundle bundle,
        IReadOnlyDictionary<string, Config> servedConfigs,
        IReadOnlyDictionary<string, Config>? previousConfigs)
    {
        var updatedKeys = servedConfigs
            .Where(entry => bundle.Configs.ContainsKey(entry.Key) || UsesAnySegment(entry.Value, bundle.Segments))
            .Select(entry => entry.Key);

        return WithDependentConfigKeys(updatedKeys, servedConfigs, previousConfigs)
            .OrderBy(key => key, StringComparer.Ordinal)
            .ToArray();
    }

    private static HashSet<string> WithDependentConfigKeys(
        IEnumerable<string> updatedKeys,
        IReadOnlyDictionary<string, Config> servedConfigs,
        IReadOnlyDictionary<string, Config>? previousConfigs)
    {
        var listedKeys = new HashSet<string>(updatedKeys, StringComparer.Ordinal);
        var newlyListedConfigs = servedConfigs
            .Concat(previousConfigs ?? new Dictionary<string, Config>())
            .Where(entry => listedKeys.Contains(entry.Key))
            .ToArray();
        while (newlyListedConfigs.Length > 0)
        {
            var newlyListedConfigIds = new HashSet<string>(
                newlyListedConfigs.Select(entry => entry.Value.Id), StringComparer.Ordinal);
            newlyListedConfigs = servedConfigs
                .Where(entry => !listedKeys.Contains(entry.Key) && HasPrerequisiteOnAnyConfig(entry.Value, newlyListedConfigIds))
                .ToArray();
            listedKeys.UnionWith(newlyListedConfigs.Select(entry => entry.Key));
        }

        return listedKeys;
    }

    private static bool HasPrerequisiteOnAnyConfig(Config definition, HashSet<string> configIds) =>
        definition.Target.Prerequisites.Any(prerequisite => configIds.Contains(prerequisite.ConfigId));

    private static bool UsesAnySegment(Config definition, IReadOnlyDictionary<string, Segment> segments) =>
        definition.Target.Rules
            .OfType<ConditionalRule>()
            .SelectMany(rule => rule.Conditions)
            .OfType<SegmentCondition>()
            .Any(condition => segments.ContainsKey(condition.SegmentId));

    private void NotifyWatchers(string[] updatedKeys, string[] removedKeys, ServedDefinitions servedDefinitions)
    {
        foreach (var key in updatedKeys.Concat(removedKeys))
        {
            NotifyWatchers(key, servedDefinitions);
        }
    }

    private void NotifyWatchers(string key, ServedDefinitions servedDefinitions)
    {
        Watcher[] entries;
        lock (_watchLock)
        {
            if (!_watchers.TryGetValue(key, out var registered))
            {
                return;
            }

            // Copied, so a watch cancelling itself cannot edit the list being walked.
            entries = [.. registered];
        }

        foreach (var watcher in entries)
        {
            try
            {
                watcher.Notify(servedDefinitions);
            }
            catch (Exception error)
            {
                // One faulty watch must not cost the others their update, nor take down the
                // thread the update arrived on.
                Log.WatchThrew(_logger, key, error);
            }
        }
    }

    private void Remove(string configKey, Watcher watcher)
    {
        lock (_watchLock)
        {
            if (_watchers.TryGetValue(configKey, out var entries) && entries.Remove(watcher) && entries.Count == 0)
            {
                _watchers.Remove(configKey);
            }
        }
    }

    private void Raise<TArgs>(EventHandler<TArgs>? handlers, TArgs args, string name)
        where TArgs : EventArgs
    {
        if (handlers is null)
        {
            return;
        }

        foreach (var handler in handlers.GetInvocationList())
        {
            try
            {
                ((EventHandler<TArgs>)handler)(this, args);
            }
            catch (Exception error)
            {
                // A faulty handler must not break the caller, nor the handlers registered after it.
                Log.HandlerThrew(_logger, name, error);
            }
        }
    }

    private void ThrowIfClosed()
    {
        if (_closed)
        {
            throw new ObjectDisposedException(nameof(ConfigDirectorClient));
        }
    }

    private static void ValidateKey(string configKey)
    {
        if (configKey is null)
        {
            throw new ArgumentNullException(nameof(configKey));
        }

        if (string.IsNullOrWhiteSpace(configKey))
        {
            throw new ArgumentException("The config key must not be empty.", nameof(configKey));
        }
    }

    private readonly record struct TypedEvaluation<T>(
        string Key,
        T Value,
        bool IsDefault,
        EvaluationReason Reason,
        string? ValueId,
        Variation? Variation,
        string? RuleId,
        string? ShareId,
        Context? Context)
    {
        internal ConfigEvaluation ToConfigEvaluation() =>
            new()
            {
                Key = Key,
                Value = Value!,
                IsDefault = IsDefault,
                Reason = Reason,
                ValueId = ValueId,
                Context = Context,
                Variation = Variation,
            };
    }

    private sealed record ServedDefinitions(
        IReadOnlyDictionary<string, Config> Configs,
        IReadOnlyDictionary<string, Segment> Segments,
        IReadOnlyDictionary<string, Config> ConfigsById);

    // Identity, not equality: two identical watches stay distinct, so cancelling one leaves the
    // other in place.
    private sealed class Watcher(Action<ServedDefinitions> notify)
    {
        internal void Notify(ServedDefinitions servedDefinitions) => notify(servedDefinitions);
    }

    private sealed class Cancellation(Action cancel) : IDisposable
    {
        public void Dispose() => cancel();
    }

    private (ITelemetryCollector Telemetry, ITransport Transport) LiveConnection(
        ConnectionPlan.Connect plan,
        ConfigDirectorClientOptions settings,
        SdkIdentity identity,
        Func<LiveConnectionMode, TransportOptions, ITransport> buildTransport,
        Func<TelemetryCollectorOptions, ITelemetryCollector> buildTelemetry)
    {
        var telemetry = buildTelemetry(
            new TelemetryCollectorOptions(plan.ServerSdkKey, plan.BaseUrl, identity, settings.LoggerFactory)
            {
                Metadata = settings.Metadata,
                EventQueueLimit = settings.Telemetry.EventQueueLimit,
                FlushInterval = settings.Telemetry.FlushInterval,
            });

        var transport = buildTransport(
            plan.Mode,
            new TransportOptions(plan.ServerSdkKey, plan.BaseUrl, OnBundle, identity, settings.LoggerFactory)
            {
                Metadata = settings.Metadata,
                PollingInterval = ResolvePollingInterval(plan.Mode, settings.Connection.PollingInterval),
                RequestTimeout = settings.Connection.Timeout,
            });

        return (telemetry, transport);
    }

    private TimeSpan ResolvePollingInterval(LiveConnectionMode mode, TimeSpan configuredInterval)
    {
        if (mode != LiveConnectionMode.Polling
            || configuredInterval >= ConnectionOptions.MinPollingInterval)
        {
            return configuredInterval;
        }

        Log.PollingIntervalRaised(
            _logger, configuredInterval, ConnectionOptions.MinPollingInterval, ConnectionOptions.MinPollingInterval, null);
        return ConnectionOptions.MinPollingInterval;
    }

    private static class Log
    {
        internal static readonly Action<ILogger, Exception?> TrackedEventNotRead =
            LoggerMessage.Define(
                LogLevel.Warning,
                new EventId(11, "TrackedEventNotRead"),
                "A tracked event was not reported because it could not be read.");

        internal static readonly Action<ILogger, TimeSpan, TimeSpan, TimeSpan, Exception?> PollingIntervalRaised =
            LoggerMessage.Define<TimeSpan, TimeSpan, TimeSpan>(
                LogLevel.Warning,
                new EventId(7, "PollingIntervalRaised"),
                "PollingInterval of {ConfiguredInterval} is below the minimum of {MinPollingInterval}. "
                    + "Using {RaisedInterval}.");

        internal static readonly Action<ILogger, TimeSpan, Exception?> InitializationTimedOut =
            LoggerMessage.Define<TimeSpan>(
                LogLevel.Warning,
                new EventId(1, "InitializationTimedOut"),
                "Timed out waiting for initialization after {Timeout}. Configs will return their "
                    + "default value until config state arrives.");

        internal static readonly Action<ILogger, Exception?> InitializationFailed =
            LoggerMessage.Define(
                LogLevel.Error,
                new EventId(8, "InitializationFailed"),
                "Initialization failed. Configs will return their default value until config state "
                    + "arrives.");

        internal static readonly Action<ILogger, string, Exception?> NoConfigState =
            LoggerMessage.Define<string>(
                LogLevel.Debug,
                new EventId(2, "NoConfigState"),
                "No config state was found for {ConfigKey}, returning the default value.");

        internal static readonly Action<ILogger, int, int, Exception?> ConfigStateUpdated =
            LoggerMessage.Define<int, int>(
                LogLevel.Debug,
                new EventId(3, "ConfigStateUpdated"),
                "Config state updated with {ConfigCount} key(s), {RemovedCount} removed.");

        internal static readonly Action<ILogger, string, Exception?> HandlerThrew =
            LoggerMessage.Define<string>(
                LogLevel.Error,
                new EventId(5, "HandlerThrew"),
                "A handler for {EventName} threw.");

        internal static readonly Action<ILogger, string, Exception?> WatchThrew =
            LoggerMessage.Define<string>(
                LogLevel.Error,
                new EventId(6, "WatchThrew"),
                "A watch on {ConfigKey} threw.");

        internal static readonly Action<ILogger, string, Exception?> InvalidContextKind =
            LoggerMessage.Define<string>(
                LogLevel.Error,
                new EventId(9, "InvalidContextKind"),
                "Ignored a context with the invalid context kind {ContextKind} and evaluated as if no "
                    + "context was supplied. A context kind has 1 to 64 characters, each a lowercase "
                    + "ASCII letter, a digit, '-' or '_'.");

        internal static readonly Action<ILogger, Exception?> InvalidContextKindsNotLogged =
            LoggerMessage.Define(
                LogLevel.Error,
                new EventId(10, "InvalidContextKindsNotLogged"),
                "Ignored a context with another invalid context kind and evaluated as if no context "
                    + "was supplied. Further invalid context kinds are not logged individually until "
                    + "the next telemetry report.");

        internal static readonly Action<ILogger, Exception?> Closed =
            LoggerMessage.Define(
                LogLevel.Debug,
                new EventId(4, "Closed"),
                "The client has been closed.");
    }
}
