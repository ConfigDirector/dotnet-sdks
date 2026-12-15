using System.Net;
using Microsoft.Extensions.Logging;

namespace ConfigDirector.Transport;

// Fetches config state once, then again on every interval. A zero interval fetches once and stops.
internal class PollingTransport : ITransport
{
    private const string Path = "server/polling/v1";

    private readonly TransportOptions _options;
    private readonly IReadOnlyDictionary<string, string> _headers;
    private readonly ILogger _logger;
    private readonly Uri _url;
    private readonly TimeSpan _interval;
    private readonly TimeSpan _requestTimeout;
    private readonly CancellationTokenSource _stop = new();
    private readonly HttpClient _http = Transports.BuildHttpClient();
    private readonly object _connectionLock = new();

    private string? _lastUpdateTimestamp;
    private CancellationTokenSource? _connection;
    private Task _scheduledPoll = Task.CompletedTask;
    private int _rejectionsInARow;

    internal string SessionId { get; } = Guid.NewGuid().ToString();

    internal PollingTransport(TransportOptions options, TimeSpan interval)
    {
        _options = options;
        _headers = Transports.RequestHeaders(options.Identity);
        _logger = options.LoggerFactory.CreateLogger<PollingTransport>();
        _url = Transports.Resolve(options.BaseUrl, Path);
        _interval = interval > TimeSpan.Zero ? interval : TimeSpan.Zero;
        _requestTimeout = options.RequestTimeout;
    }

    internal PollingTransport(TransportOptions options)
        : this(options, options.PollingInterval)
    {
    }

    public async Task ConnectAsync(CancellationToken cancellationToken)
    {
        await StopConnectionAsync().ConfigureAwait(false);

        var connection = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        lock (_connectionLock)
        {
            _connection = connection;
        }

        try
        {
            await PollThenScheduleAsync(connection, applicationAskedForThePoll: true, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            PollAgainAfterIfCurrent(_interval, connection);
            throw;
        }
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

    private async Task PollThenScheduleAsync(
        CancellationTokenSource connection, bool applicationAskedForThePoll, CancellationToken cancellationToken)
    {
        var settledPoll = await SettledPollAsync(cancellationToken).ConfigureAwait(false);
        switch (OutcomeOfPollWithTheNextPollScheduled(connection, settledPoll, applicationAskedForThePoll))
        {
            case PollOutcome.Accepted:
                return;
            case PollOutcome.RejectionReportedInFull rejection:
                Log.Rejected(_logger, rejection.Error.Message, null);
                throw rejection.Error;
            case PollOutcome.RejectionLoggedAsAWarning rejection:
                Log.RejectedAgain(
                    _logger, rejection.RejectionInWords, Retries.WaitInWords(rejection.NextPollAfter), null);
                return;
            case PollOutcome.AnotherFailure failure:
                throw failure.Error;
            case PollOutcome.AcceptedForAReplacedConnection:
                return;
            case PollOutcome.FailedForAReplacedConnection failure:
                throw failure.Error;
            default:
                throw new InvalidOperationException("The outcome of the poll is not one the transport knows.");
        }
    }

    private PollOutcome OutcomeOfPollWithTheNextPollScheduled(
        CancellationTokenSource connection, SettledPoll settledPoll, bool applicationAskedForThePoll)
    {
        lock (_connectionLock)
        {
            if (!ReferenceEquals(_connection, connection))
            {
                return OutcomeForAReplacedConnection(settledPoll);
            }

            var outcome = OutcomeOfPoll(settledPoll, applicationAskedForThePoll);
            PollAgainAfter(outcome.NextPollAfter, connection);
            return outcome;
        }
    }

    private static PollOutcome OutcomeForAReplacedConnection(SettledPoll settledPoll) =>
        settledPoll is SettledPoll.Failed failed
            ? new PollOutcome.FailedForAReplacedConnection(failed.Failure)
            : new PollOutcome.AcceptedForAReplacedConnection();

    private PollOutcome.ForTheCurrentConnection OutcomeOfPoll(SettledPoll settledPoll, bool applicationAskedForThePoll)
    {
        if (settledPoll is not SettledPoll.Failed failed)
        {
            _rejectionsInARow = 0;
            return new PollOutcome.Accepted(_interval);
        }

        var retry = Retries.OfAFailedPoll(new FailedPoll(
            PollRejected: failed.Rejected,
            RejectionsInARowBefore: _rejectionsInARow,
            ApplicationAskedForThePoll: applicationAskedForThePoll,
            RandomFraction: _options.RandomFraction(),
            PollingInterval: _interval));
        _rejectionsInARow = retry.RejectionsInARow;

        return retry.Kind switch
        {
            RetryKind.RejectionReportedInFull => new PollOutcome.RejectionReportedInFull(
                Transports.RejectionError(failed.Failure, retry.Wait), retry.Wait),
            RetryKind.RejectionLoggedAsAWarning => new PollOutcome.RejectionLoggedAsAWarning(
                failed.Failure.Message, retry.Wait),
            RetryKind.AnotherFailure => new PollOutcome.AnotherFailure(failed.Failure, retry.Wait),
            _ => throw new InvalidOperationException("The retry is not one the transport knows."),
        };
    }

    private void PollAgainAfterIfCurrent(TimeSpan wait, CancellationTokenSource connection)
    {
        lock (_connectionLock)
        {
            if (ReferenceEquals(_connection, connection))
            {
                PollAgainAfter(wait, connection);
            }
        }
    }

    private void PollAgainAfter(TimeSpan wait, CancellationTokenSource connection)
    {
        if (_interval > TimeSpan.Zero)
        {
            _scheduledPoll = ScheduledPollAsync(wait, connection, pollToFinishFirst: _scheduledPoll);
        }
    }

    private async Task ScheduledPollAsync(TimeSpan wait, CancellationTokenSource connection, Task pollToFinishFirst)
    {
        try
        {
            await pollToFinishFirst.ConfigureAwait(false);
            await _options.Wait(wait, connection.Token).ConfigureAwait(false);
            await PollThenScheduleAsync(connection, applicationAskedForThePoll: false, connection.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (ConfigDirectorConnectionException failure)
        {
            Log.PollFailed(_logger, failure);
        }
    }

    private async Task StopConnectionAsync()
    {
        CancellationTokenSource? connection;
        Task scheduledPoll;
        lock (_connectionLock)
        {
            connection = _connection;
            scheduledPoll = _scheduledPoll;
            _connection = null;
            _scheduledPoll = Task.CompletedTask;
        }

        if (connection is null)
        {
            return;
        }

        connection.Cancel();
        await scheduledPoll.ConfigureAwait(false);
        connection.Dispose();
    }

    private async Task<SettledPoll> SettledPollAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await FetchAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (ConfigDirectorConnectionException failure)
        {
            return new SettledPoll.Failed(failure, Rejected: false);
        }
    }

    private async Task<SettledPoll> FetchAsync(CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (_requestTimeout > TimeSpan.Zero)
        {
            deadline.CancelAfter(_requestTimeout);
        }

        try
        {
            return await RequestAsync(deadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // Reported as a connection failure rather than allowed to surface as cancellation: one
            // request outrunning its deadline is a poll to retry, and the loop reads cancellation
            // as the signal to stop polling altogether.
            throw new ConfigDirectorConnectionException(
                $"The request to {_url} did not complete within {_requestTimeout}.");
        }
    }

    private async Task<SettledPoll> RequestAsync(CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, _url)
        {
            Content = Transports.JsonBody(Transports.RequestPayload(_options, _lastUpdateTimestamp, SessionId)),
        };

        foreach (var header in _headers)
        {
            request.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }

        using var response = await Send(request, cancellationToken).ConfigureAwait(false);
        var status = (int)response.StatusCode;

        if (status == (int)HttpStatusCode.NoContent)
        {
            // The server has nothing newer than the timestamp that was sent.
            return new SettledPoll.Accepted();
        }

        var body = await ReadBodyAsync(response.Content, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            return Retries.IsRejectionStatus(status)
                ? new SettledPoll.Failed(Transports.Rejection(status, body), Rejected: true)
                : throw new ConfigDirectorConnectionException($"Connection failed with status: {status}", status);
        }

        ConfigBundle bundle;
        try
        {
            bundle = BundleParser.Parse(body, _logger);
        }
        catch (Exception error) when (error is BundleFormatException or NotAConfigBundleException)
        {
            throw new ConfigDirectorConnectionException(
                $"Failed to parse the response from the server: {error.Message}", error);
        }

        if (bundle.Timestamp is not null)
        {
            _lastUpdateTimestamp = bundle.Timestamp;
        }

        _options.OnBundle(bundle);
        return new SettledPoll.Accepted();
    }

    private static Task<string> ReadBodyAsync(HttpContent content, CancellationToken cancellationToken) =>
#if NET8_0_OR_GREATER
        content.ReadAsStringAsync(cancellationToken);
#else
        content.ReadAsStringAsync();
#endif

    private async Task<HttpResponseMessage> Send(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        try
        {
            return await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException error)
        {
            // Refused, unresolved, reset -- all worth retrying on the next interval.
            throw new ConfigDirectorConnectionException($"Connection to {_url} failed.", error);
        }
    }

    private abstract record SettledPoll
    {
        internal sealed record Accepted : SettledPoll;

        internal sealed record Failed(ConfigDirectorConnectionException Failure, bool Rejected) : SettledPoll;
    }

    private abstract record PollOutcome
    {
        internal abstract record ForTheCurrentConnection(TimeSpan NextPollAfter) : PollOutcome;

        internal sealed record Accepted(TimeSpan NextPollAfter) : ForTheCurrentConnection(NextPollAfter);

        internal sealed record RejectionReportedInFull(ConfigDirectorConnectionException Error, TimeSpan NextPollAfter)
            : ForTheCurrentConnection(NextPollAfter);

        internal sealed record RejectionLoggedAsAWarning(string RejectionInWords, TimeSpan NextPollAfter)
            : ForTheCurrentConnection(NextPollAfter);

        internal sealed record AnotherFailure(ConfigDirectorConnectionException Error, TimeSpan NextPollAfter)
            : ForTheCurrentConnection(NextPollAfter);

        internal sealed record AcceptedForAReplacedConnection : PollOutcome;

        internal sealed record FailedForAReplacedConnection(ConfigDirectorConnectionException Error) : PollOutcome;
    }

    private static class Log
    {
        internal static readonly Action<ILogger, Exception?> PollFailed =
            LoggerMessage.Define(LogLevel.Error, new EventId(1, "PollFailed"), "A poll for config state failed.");

        internal static readonly Action<ILogger, string, Exception?> Rejected =
            LoggerMessage.Define<string>(LogLevel.Error, new EventId(3, "Rejected"), "{Reason}");

        internal static readonly Action<ILogger, string, string, Exception?> RejectedAgain =
            LoggerMessage.Define<string, string>(
                LogLevel.Warning,
                new EventId(4, "RejectedAgain"),
                "{Rejection} again. The client will try again in {Wait}.");
    }
}
