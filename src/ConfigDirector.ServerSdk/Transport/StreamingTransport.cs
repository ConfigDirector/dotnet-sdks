using ConfigDirector.EventSource;
using Microsoft.Extensions.Logging;

namespace ConfigDirector.Transport;

// Keeps a connection open and applies config state as it arrives.
internal sealed class StreamingTransport : ITransport
{
    private const string Path = "server/sse/v1";
    private const string HeartbeatPath = "server/heartbeat/v1";

    // Fixed by the protocol rather than configurable: the dashboard decides a streaming session
    // has died by how long ago its last heartbeat arrived, so every SDK beats on the same interval.
    private static readonly TimeSpan DefaultHeartbeatInterval = TimeSpan.FromSeconds(90);

    // Past this many attempts a reconnect is no longer routine and deserves a louder log level.
    private const int QuietAttempts = 5;

    // The server sends a keepalive comment every 15 seconds, so three missed in a row means a dead
    // connection rather than a quiet one.
    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(45);

    private readonly TransportOptions _options;
    private readonly IReadOnlyDictionary<string, string> _headers;
    private readonly ILogger _logger;
    private readonly CancellationTokenSource _stop = new();
    private readonly HttpClient _http = Transports.BuildHttpClient();

    private readonly Uri _url;
    private readonly Uri _heartbeatUrl;
    private readonly TimeSpan _heartbeatInterval;

    // One connection at a time: a new ConnectAsync stops the loops of the previous one before it
    // starts its own, and each connection settles its own waiter.
    private CancellationTokenSource? _connection;
    private Task _reading = Task.CompletedTask;
    private Task _beating = Task.CompletedTask;
    private volatile string? _sessionId;
    private volatile bool _connected;
    private int _rejectionsInARow;

    internal StreamingTransport(TransportOptions options)
        : this(options, DefaultHeartbeatInterval)
    {
    }

    // The interval is injectable so a test can see a heartbeat in milliseconds rather than in
    // minutes; the public API offers no way to change it.
    internal StreamingTransport(TransportOptions options, TimeSpan heartbeatInterval)
    {
        _options = options;
        _headers = Transports.RequestHeaders(options.Identity);
        _logger = options.LoggerFactory.CreateLogger<StreamingTransport>();
        _url = Transports.Resolve(options.BaseUrl, Path);
        _heartbeatUrl = Transports.Resolve(options.BaseUrl, HeartbeatPath);
        _heartbeatInterval = heartbeatInterval;
    }

    internal string? SessionId => _sessionId;

    internal TimeSpan HeartbeatInterval => _heartbeatInterval;

    private byte[] BuildRequestPayload()
    {
        var sessionId = Guid.NewGuid().ToString();
        _sessionId = sessionId;
        return Transports.RequestPayload(_options, null, sessionId);
    }

    public async Task ConnectAsync(CancellationToken cancellationToken)
    {
        await StopConnectionAsync().ConfigureAwait(false);

        var connection = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        var settled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _connection = connection;
        _reading = ReadAsync(NewStreamClient(settled), settled, connection.Token);
        _beating = BeatAsync(connection.Token);

        // Returning on the timeout is not a failure: the stream keeps retrying in the background,
        // and the client reports itself unready until config state arrives.
        await settled.Task.WaitOrCancel(cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        if (!_stop.IsCancellationRequested)
        {
            _stop.Cancel();
        }

        await StopConnectionAsync().ConfigureAwait(false);

        _stop.Dispose();
        _http.Dispose();
    }

    private async Task StopConnectionAsync()
    {
        var connection = _connection;
        if (connection is null)
        {
            return;
        }

        _connection = null;
        connection.Cancel();

        try
        {
            await _reading.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // The stream stopping is what was asked for.
        }

        await _beating.ConfigureAwait(false);
        connection.Dispose();
        _connected = false;
    }

    private async Task BeatAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (true)
            {
                await Task.Delay(_heartbeatInterval, cancellationToken).ConfigureAwait(false);
                await SendHeartbeatAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Stopped.
        }
    }

    private async Task SendHeartbeatAsync(CancellationToken cancellationToken)
    {
        var sessionId = _sessionId;
        if (!_connected || sessionId is null)
        {
            return;
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, _heartbeatUrl)
        {
            Content = Transports.JsonBody(Transports.HeartbeatPayload(_options.ServerSdkKey, sessionId)),
        };

        foreach (var header in _headers)
        {
            request.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }

        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(_heartbeatInterval);
            using var response = await _http.SendAsync(request, deadline.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                Log.HeartbeatFailed(_logger, null);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error)
        {
            // A missed heartbeat is not worth disturbing the stream over; the server tolerates
            // gaps, and a connection problem shows up on the stream itself soon enough.
            Log.HeartbeatFailed(_logger, error);
        }
    }

    private SseClient NewStreamClient(TaskCompletionSource<bool> settled)
    {
        var applicationAskedForTheRequest = true;
        return new SseClient(
            _http,
            new SseClientOptions(_url)
            {
                Method = HttpMethod.Post,
                Headers = _headers,
                Body = () => Transports.JsonBody(BuildRequestPayload()),
                IdleTimeout = ReadTimeout,
                ReconnectDelay = reconnect =>
                {
                    var askedForThisRequest = applicationAskedForTheRequest;
                    applicationAskedForTheRequest = false;
                    return ReconnectDelay(reconnect, askedForThisRequest, settled);
                },
                Wait = _options.Wait,
                Connected = () =>
                {
                    _connected = true;
                    _rejectionsInARow = 0;
                    applicationAskedForTheRequest = false;
                    Log.Connected(_logger, null);
                },
                Disconnected = () => _connected = false,
            },
            _logger);
    }

    private async Task ReadAsync(SseClient stream, TaskCompletionSource<bool> settled, CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var message in stream.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                Apply(message.Data, message.EventType, settled);
            }
        }
        catch (OperationCanceledException)
        {
            // Stopped.
        }
        catch (Exception error)
        {
            // The read loop must not die without saying why.
            Log.ReadStopped(_logger, error);
            settled.TrySetException(error);
        }
    }

    private void Apply(string data, string eventType, TaskCompletionSource<bool> settled)
    {
        ConfigBundle bundle;
        try
        {
            bundle = BundleParser.Parse(data, _logger);
        }
        catch (NotAConfigBundleException)
        {
            // A heartbeat, or any other frame the stream carries alongside config updates. Skipped
            // rather than applied: an empty bundle would read as a full one and clear config state.
            Log.IgnoredEvent(_logger, eventType, null);
            return;
        }
        catch (BundleFormatException error)
        {
            Log.UnreadableUpdate(_logger, error);
            return;
        }

        _options.OnBundle(bundle);
        settled.TrySetResult(true);
    }

    private TimeSpan ReconnectDelay(
        SseReconnect reconnect, bool applicationAskedForTheRequest, TaskCompletionSource<bool> settled)
    {
        var retry = Retries.OfAFailedRequest(new FailedRequest(
            RequestRejected: Retries.IsRejectionStatus(reconnect.Status),
            RejectionsInARowBefore: _rejectionsInARow,
            FailedAttemptsInARow: reconnect.Attempt,
            ApplicationAskedForTheRequest: applicationAskedForTheRequest,
            RandomFraction: _options.RandomFraction()));
        _rejectionsInARow = retry.RejectionsInARow;

        switch (retry.Kind)
        {
            case RetryKind.RejectionReportedInFull:
                var error = Transports.RejectionError(
                    Transports.Rejection(reconnect.Status.GetValueOrDefault(), null), retry.Wait);
                Log.Rejected(_logger, error.Message, null);
                settled.TrySetException(error);
                return retry.Wait;
            case RetryKind.RejectionLoggedAsAWarning:
                Log.RejectedAgain(
                    _logger,
                    Transports.RejectionInWords(reconnect.Status.GetValueOrDefault(), null),
                    Retries.WaitInWords(retry.Wait),
                    null);
                return retry.Wait;
            case RetryKind.AnotherFailure:
                LogReconnectAttempt(reconnect.Attempt, retry.Wait);
                return retry.Wait;
            default:
                throw new InvalidOperationException("The retry is not one the transport knows.");
        }
    }

    private void LogReconnectAttempt(int attempt, TimeSpan wait)
    {
        if (attempt <= QuietAttempts)
        {
            Log.Reconnecting(_logger, attempt, wait, null);
        }
        else
        {
            Log.ReconnectingLate(_logger, attempt, wait, null);
        }
    }

    private static class Log
    {
        internal static readonly Action<ILogger, Exception?> Connected =
            LoggerMessage.Define(LogLevel.Debug, new EventId(1, "Connected"), "Connected to the config stream.");

        internal static readonly Action<ILogger, string, Exception?> IgnoredEvent =
            LoggerMessage.Define<string>(
                LogLevel.Debug,
                new EventId(2, "IgnoredEvent"),
                "Ignoring a '{EventType}' event, which carries no config state.");

        internal static readonly Action<ILogger, Exception?> UnreadableUpdate =
            LoggerMessage.Define(
                LogLevel.Error,
                new EventId(3, "UnreadableUpdate"),
                "A config update could not be read.");

        internal static readonly Action<ILogger, int, TimeSpan, Exception?> Reconnecting =
            LoggerMessage.Define<int, TimeSpan>(
                LogLevel.Information,
                new EventId(4, "Reconnecting"),
                "Scheduling reconnect attempt #{Attempt} in {Delay}.");

        internal static readonly Action<ILogger, int, TimeSpan, Exception?> ReconnectingLate =
            LoggerMessage.Define<int, TimeSpan>(
                LogLevel.Warning,
                new EventId(5, "ReconnectingLate"),
                "Scheduling reconnect attempt #{Attempt} in {Delay}.");

        internal static readonly Action<ILogger, string, Exception?> Rejected =
            LoggerMessage.Define<string>(LogLevel.Error, new EventId(6, "Rejected"), "{Reason}");

        internal static readonly Action<ILogger, Exception?> ReadStopped =
            LoggerMessage.Define(
                LogLevel.Error,
                new EventId(7, "ReadStopped"),
                "The config stream stopped unexpectedly.");

        internal static readonly Action<ILogger, Exception?> HeartbeatFailed =
            LoggerMessage.Define(
                LogLevel.Debug,
                new EventId(8, "HeartbeatFailed"),
                "A heartbeat could not be delivered.");

        internal static readonly Action<ILogger, string, string, Exception?> RejectedAgain =
            LoggerMessage.Define<string, string>(
                LogLevel.Warning,
                new EventId(9, "RejectedAgain"),
                "{Rejection} again. The client will try again in {Wait}.");
    }
}
