using ConfigDirector.Transport;
using Microsoft.Extensions.Logging;

namespace ConfigDirector.Telemetry;

// Collects config evaluations and reports them on an interval.
internal sealed class TelemetryCollector : ITelemetryCollector
{
    // The first report comes early so that a process which runs briefly still reports what it
    // evaluated, without outrunning an interval shorter than that.
    private static readonly TimeSpan EarliestFirstFlush = TimeSpan.FromSeconds(5);

    // The queue limit is split between the two things a report carries. Evaluations outnumber the
    // distinct contexts they were evaluated against by a wide margin, so they get the larger share.
    private const int EvaluationShare = 7;

    private readonly ILogger _logger;
    private readonly TimeSpan _flushInterval;
    private readonly HttpEventReporter _reporter;
    private readonly EventQueue _events;
    private readonly ContextRegistry _contexts;
    private readonly InvalidContextSubmissions _invalidContexts = new();
    private readonly TrackedEventQueue _trackedEvents = new();
    private readonly Func<TimeSpan, CancellationToken, Task> _wait;
    private readonly Func<double> _randomFraction;

    private readonly SemaphoreSlim _flushing = new(1, 1);
    private readonly CancellationTokenSource _stop = new();
    private readonly object _scheduleLock = new();
    private readonly Task _runningScheduledSteps;

    private ScheduledStep? _scheduledStep;
    private CancellationTokenSource _replacementOfTheScheduledStep = new();
    private volatile bool _closed;
    private volatile bool _pausedAfterARejectedReport;
    private int _rejectedReportsInARow;

    internal TelemetryCollector(TelemetryCollectorOptions options)
    {
        _logger = options.LoggerFactory.CreateLogger<TelemetryCollector>();
        _flushInterval = options.FlushInterval;
        _reporter = new HttpEventReporter(
            options.ServerSdkKey, options.BaseUrl, options.Identity, options.Metadata, options.LoggerFactory);
        _wait = options.Wait;
        _randomFraction = options.RandomFraction;

        var evaluationLimit = options.EventQueueLimit * EvaluationShare / 10;
        _events = new EventQueue(evaluationLimit);
        _contexts = new ContextRegistry(options.EventQueueLimit - evaluationLimit);

        _scheduledStep = new ScheduledStep.Flush(
            _flushInterval < EarliestFirstFlush ? _flushInterval : EarliestFirstFlush);
        _runningScheduledSteps = RunScheduledStepsAsync();
    }

    private bool IsCollecting => !_closed && !_pausedAfterARejectedReport;

    public void Record<T>(
        string key,
        T defaultValue,
        T value,
        bool usedDefault,
        EvaluationReason reason,
        Context? context,
        ConfigType? configType,
        string? valueId,
        string? variationId,
        string? ruleId,
        string? shareId)
    {
        if (!IsCollecting)
        {
            return;
        }

        var reportedContext = ReportedContext.Of(context);
        if (context is not null && reportedContext.Identifier is { } identifier)
        {
            if (ContextSizeLimits.FirstSizeLimitPassedBy(context) is { } passedSizeLimit)
            {
                _invalidContexts.RecordOverSizeLimit(passedSizeLimit);
            }
            else
            {
                _contexts.Add(identifier, context);
            }
        }

        _events.Push(EvaluatedConfigEvent.Create(
            key, defaultValue, value, usedDefault, reason, reportedContext.Identifier, configType, valueId, reportedContext.Kind, variationId, ruleId, shareId));
    }

    public InvalidContextLogging RecordInvalidContext(string kindSample) =>
        _closed ? InvalidContextLogging.LogKind : _invalidContexts.Record(kindSample);

    public void RecordTrackedEvent(TrackedEventAdmission admission)
    {
        if (!IsCollecting)
        {
            return;
        }

        foreach (var warning in _trackedEvents.Add(admission))
        {
            Log.TrackedEventWarning(_logger, TrackedEventWarnings.MessageOf(warning), null);
        }
    }

    internal async Task FlushAsync(CancellationToken cancellationToken)
    {
        lock (_scheduleLock)
        {
            if (!IsCollecting)
            {
                return;
            }

            Schedule(null);
        }

        await FlushHeldTelemetryAsync(cancellationToken).ConfigureAwait(false);
    }

    // Reports whatever is left and stops collecting.
    public async ValueTask DisposeAsync()
    {
        lock (_scheduleLock)
        {
            if (_closed)
            {
                return;
            }

            _closed = true;
            Schedule(null);
        }

        _stop.Cancel();
        await _runningScheduledSteps.ConfigureAwait(false);
        await FlushHeldTelemetryAsync(CancellationToken.None).ConfigureAwait(false);
        DiscardHeldTelemetry();

        await _reporter.DisposeAsync().ConfigureAwait(false);
        _replacementOfTheScheduledStep.Dispose();
        _stop.Dispose();
        _flushing.Dispose();
    }

    private async Task RunScheduledStepsAsync()
    {
        try
        {
            while (true)
            {
                ScheduledStep? step;
                CancellationToken replacementOfTheStep;
                lock (_scheduleLock)
                {
                    step = _scheduledStep;
                    replacementOfTheStep = _replacementOfTheScheduledStep.Token;
                }

                using var waiting = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token, replacementOfTheStep);
                try
                {
                    await _wait(step?.Wait ?? Timeout.InfiniteTimeSpan, waiting.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!_stop.IsCancellationRequested)
                {
                    continue;
                }

                await RunIfStillScheduledAsync(step).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }
    }

    private async Task RunIfStillScheduledAsync(ScheduledStep? step)
    {
        lock (_scheduleLock)
        {
            if (step is null || !ReferenceEquals(_scheduledStep, step))
            {
                return;
            }

            switch (step)
            {
                case ScheduledStep.Flush:
                    Schedule(null);
                    break;
                case ScheduledStep.EndOfThePause:
                    CollectAgainAfterThePause();
                    return;
                default:
                    throw new InvalidOperationException("The scheduled step is not one the collector knows.");
            }
        }

        await FlushHeldTelemetryAsync(CancellationToken.None).ConfigureAwait(false);
    }

    private async Task FlushHeldTelemetryAsync(CancellationToken cancellationToken)
    {
        var outcomeOfReporting = await OutcomeOfReportingHeldTelemetryAsync(cancellationToken).ConfigureAwait(false);
        lock (_scheduleLock)
        {
            switch (OutcomeOfFlushAfter(outcomeOfReporting))
            {
                case FlushOutcome.Reported { ReportOutcome: TelemetryReportOutcome.Accepted }:
                    _rejectedReportsInARow = 0;
                    Schedule(new ScheduledStep.Flush(_flushInterval));
                    return;
                case FlushOutcome.Reported { ReportOutcome: TelemetryReportOutcome.NothingToReport }:
                case FlushOutcome.Reported { ReportOutcome: TelemetryReportOutcome.AnotherFailure }:
                    Schedule(new ScheduledStep.Flush(_flushInterval));
                    return;
                case FlushOutcome.Reported { ReportOutcome: TelemetryReportOutcome.Rejected rejected }:
                    PauseAfterARejectedReport(rejected.Status);
                    return;
                case FlushOutcome.RejectedAfterClose rejectedAfterClose:
                    Log.RejectedAfterClose(_logger, rejectedAfterClose.Status, null);
                    return;
                case FlushOutcome.OvertakenByThePause:
                case FlushOutcome.AnsweredAfterClose:
                    return;
                default:
                    throw new InvalidOperationException("The outcome of the flush is not one the collector knows.");
            }
        }
    }

    private FlushOutcome OutcomeOfFlushAfter(FlushOutcome outcomeOfReporting)
    {
        if (_closed)
        {
            return outcomeOfReporting is FlushOutcome.Reported { ReportOutcome: TelemetryReportOutcome.Rejected rejected }
                ? new FlushOutcome.RejectedAfterClose(rejected.Status)
                : new FlushOutcome.AnsweredAfterClose();
        }

        if (_pausedAfterARejectedReport
            && outcomeOfReporting is not FlushOutcome.Reported { ReportOutcome: TelemetryReportOutcome.Rejected })
        {
            return new FlushOutcome.OvertakenByThePause();
        }

        return outcomeOfReporting;
    }

    private async Task<FlushOutcome> OutcomeOfReportingHeldTelemetryAsync(CancellationToken cancellationToken)
    {
        await _flushing.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            var heldTelemetry = TakeHeldTelemetry();
            if (_pausedAfterARejectedReport)
            {
                return new FlushOutcome.OvertakenByThePause();
            }

            return new FlushOutcome.Reported(
                await _reporter.ReportAsync(heldTelemetry, cancellationToken).ConfigureAwait(false));
        }
        catch (Exception error)
        {
            Log.ReportFailed(_logger, error);
            return new FlushOutcome.Reported(new TelemetryReportOutcome.AnotherFailure());
        }
        finally
        {
            _flushing.Release();
        }
    }

    private EventReport TakeHeldTelemetry()
    {
        var snapshot = _events.TakeSnapshot();
        var (contexts, droppedContexts) = _contexts.TakeSnapshot();
        return new EventReport(
            Aggregation.Aggregate(
                [.. snapshot.Events.Select(evaluation => evaluation.Compacted())],
                snapshot.StartTime,
                snapshot.EndTime),
            snapshot.DroppedCount,
            contexts,
            droppedContexts,
            _invalidContexts.TakeSnapshot(),
            _trackedEvents.TakeBatch());
    }

    private void PauseAfterARejectedReport(int status)
    {
        var pause = Retries.TelemetryPauseAfterARejectedReport(
            new RejectedTelemetryReport(_rejectedReportsInARow, _randomFraction()));
        _rejectedReportsInARow = pause.RejectedReportsInARow;
        _pausedAfterARejectedReport = true;
        DiscardHeldTelemetry();
        Log.Paused(_logger, status, Retries.WaitInWords(pause.Pause), null);
        Schedule(new ScheduledStep.EndOfThePause(pause.Pause));
    }

    private void CollectAgainAfterThePause()
    {
        _pausedAfterARejectedReport = false;
        DiscardHeldTelemetry();
        Schedule(new ScheduledStep.Flush(_flushInterval));
    }

    private void DiscardHeldTelemetry()
    {
        _events.Clear();
        _contexts.Clear();
        _invalidContexts.Clear();
        _trackedEvents.Clear();
    }

    private void Schedule(ScheduledStep? step)
    {
        _scheduledStep = step;
        _replacementOfTheScheduledStep.Cancel();
        _replacementOfTheScheduledStep = new CancellationTokenSource();
    }

    private abstract record ScheduledStep(TimeSpan Wait)
    {
        internal sealed record Flush(TimeSpan Wait) : ScheduledStep(Wait);

        internal sealed record EndOfThePause(TimeSpan Wait) : ScheduledStep(Wait);
    }

    private abstract record FlushOutcome
    {
        internal sealed record Reported(TelemetryReportOutcome ReportOutcome) : FlushOutcome;

        internal sealed record OvertakenByThePause : FlushOutcome;

        internal sealed record RejectedAfterClose(int Status) : FlushOutcome;

        internal sealed record AnsweredAfterClose : FlushOutcome;
    }

    private static class Log
    {
        internal static readonly Action<ILogger, Exception?> ReportFailed =
            LoggerMessage.Define(
                LogLevel.Warning,
                new EventId(1, "ReportFailed"),
                "Error reporting telemetry data.");

        internal static readonly Action<ILogger, int, string, Exception?> Paused =
            LoggerMessage.Define<int, string>(
                LogLevel.Warning,
                new EventId(2, "Paused"),
                "A telemetry report was rejected with status {Status}. Telemetry is paused for {Pause}.");

        internal static readonly Action<ILogger, string, Exception?> TrackedEventWarning =
            LoggerMessage.Define<string>(
                LogLevel.Warning,
                new EventId(3, "TrackedEventWarning"),
                "{Warning} Further tracked events like it are not logged until the next telemetry batch is sent.");

        internal static readonly Action<ILogger, int, Exception?> RejectedAfterClose =
            LoggerMessage.Define<int>(
                LogLevel.Warning,
                new EventId(4, "RejectedAfterClose"),
                "A telemetry report was rejected with status {Status}.");
    }
}
