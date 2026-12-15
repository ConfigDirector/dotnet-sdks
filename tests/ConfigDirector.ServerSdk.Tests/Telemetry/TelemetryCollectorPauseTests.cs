using System.Net;
using System.Text.Json;
using ConfigDirector.Telemetry;
using ConfigDirector.Tests.Integration;
using Microsoft.Extensions.Logging;

namespace ConfigDirector.Tests.Telemetry;

public sealed class TelemetryCollectorPauseTests : IDisposable
{
    private const double RandomFractionOfTheShortestPause = 0;

    private static readonly double RandomFractionOfTheLongestPause = Math.BitDecrement(1.0);
    private static readonly TimeSpan InitialFlush = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan FlushInterval = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ShortestFirstPause = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan LongestFirstPause = TimeSpan.FromMilliseconds(59_999);
    private static readonly TimeSpan ShortestSecondPause = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan OneSecondIntoThePause = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan OneMillisecond = TimeSpan.FromMilliseconds(1);

    private readonly SdkServer _server = new();
    private readonly CapturingLoggerFactory _loggerFactory = new();
    private readonly ControlledClock _clock = new();

    [Fact]
    public async Task SendsNoReportDuringThePauseAfterA401()
    {
        _server.Replies(HttpStatusCode.Unauthorized);
        await using var collector = Collector();
        Record(collector);
        await ReportOnTheInitialFlushAsync(ShortestFirstPause);
        _clock.Advance(OneSecondIntoThePause);
        Record(collector, "evaluated-during-the-pause");

        _clock.Advance(ShortestFirstPause - OneSecondIntoThePause - OneMillisecond);

        _server.Requests.ShouldBe(1);
    }

    [Fact]
    public async Task ReportsOnlyWhatWasEvaluatedAfterThePauseEnded()
    {
        _server.Replies(HttpStatusCode.Unauthorized);
        await using var collector = Collector();
        Record(collector);
        await ReportOnTheInitialFlushAsync(ShortestFirstPause);
        _clock.Advance(OneSecondIntoThePause);
        Record(collector, "evaluated-during-the-pause");
        await EndThePauseAsync(ShortestFirstPause - OneSecondIntoThePause);

        Record(collector, "evaluated-after-the-pause");
        await FlushOnTheIntervalAsync(2);

        EvaluatedKeysOf(_server.Bodies[^1]).ShouldBe(["evaluated-after-the-pause"]);
    }

    [Fact]
    public async Task ReportsNoContextCapturedDuringThePause()
    {
        _server.Replies(HttpStatusCode.Unauthorized);
        await using var collector = Collector();
        Record(collector);
        await ReportOnTheInitialFlushAsync(ShortestFirstPause);
        _clock.Advance(OneSecondIntoThePause);
        Record(collector, context: new Context { Id = "seen-during-the-pause" });
        await EndThePauseAsync(ShortestFirstPause - OneSecondIntoThePause);

        Record(collector, context: new Context { Id = "seen-after-the-pause" });
        await FlushOnTheIntervalAsync(2);

        CapturedContextIdentifiersOf(_server.Bodies[^1]).ShouldBe(["seen-after-the-pause"]);
    }

    [Fact]
    public async Task ReportsNoInvalidContextKindRecordedDuringThePause()
    {
        _server.Replies(HttpStatusCode.Unauthorized);
        await using var collector = Collector();
        Record(collector);
        await ReportOnTheInitialFlushAsync(ShortestFirstPause);
        _clock.Advance(OneSecondIntoThePause);
        collector.RecordInvalidContext("Tenant");
        await EndThePauseAsync(ShortestFirstPause - OneSecondIntoThePause);

        Record(collector);
        await FlushOnTheIntervalAsync(2);

        InvalidContextsOf(_server.Bodies[^1]).ShouldBeEmpty();
    }

    [Fact]
    public async Task SendsNoReportForAnInvalidContextKindRecordedDuringThePause()
    {
        _server.Replies(HttpStatusCode.Unauthorized);
        await using var collector = Collector();
        Record(collector);
        await ReportOnTheInitialFlushAsync(ShortestFirstPause);
        _clock.Advance(OneSecondIntoThePause);
        collector.RecordInvalidContext("Tenant");
        await EndThePauseAsync(ShortestFirstPause - OneSecondIntoThePause);

        _clock.Advance(FlushInterval);
        await _clock.UntilWaitingForAsync(FlushInterval);

        _server.Requests.ShouldBe(1);
    }

    [Fact]
    public async Task CountsNothingEvaluatedDuringThePauseAsDropped()
    {
        _server.Replies(HttpStatusCode.Unauthorized);
        await using var collector = Collector(eventQueueLimit: 2);
        Record(collector);
        await ReportOnTheInitialFlushAsync(ShortestFirstPause);
        _clock.Advance(OneSecondIntoThePause);
        Record(collector, "evaluated-during-the-pause");
        Record(collector, "also-evaluated-during-the-pause");
        await EndThePauseAsync(ShortestFirstPause - OneSecondIntoThePause);

        Record(collector, "evaluated-after-the-pause");
        await FlushOnTheIntervalAsync(2);

        DroppedEvaluationsOf(_server.Bodies[^1]).ShouldBe(0);
    }

    [Fact]
    public async Task ReportsNoEvaluationMadeWhileTheRejectedReportWasInFlight()
    {
        await using var collector = Collector();
        await PauseAfterAnEvaluationDuringTheRejectedReportAsync(collector);

        Record(collector, "evaluated-after-the-pause");
        await FlushOnTheIntervalAsync(2);

        EvaluatedKeysOf(_server.Bodies[^1]).ShouldBe(["evaluated-after-the-pause"]);
    }

    [Fact]
    public async Task ReportsNoContextCapturedWhileTheRejectedReportWasInFlight()
    {
        await using var collector = Collector();
        await PauseAfterAnEvaluationDuringTheRejectedReportAsync(collector);

        Record(collector, "evaluated-after-the-pause");
        await FlushOnTheIntervalAsync(2);

        CapturedContextIdentifiersOf(_server.Bodies[^1]).ShouldBeEmpty();
    }

    [Fact]
    public async Task LogsOneWarningNamingTheStatusAndThePause()
    {
        _server.Replies(HttpStatusCode.Unauthorized);
        await using var collector = Collector();
        Record(collector);

        await ReportOnTheInitialFlushAsync(ShortestFirstPause);

        Warnings().ShouldBe(["A telemetry report was rejected with status 401. Telemetry is paused for 30 seconds."]);
    }

    [Fact]
    public async Task LogsThePauseUnderEventId2()
    {
        _server.Replies(HttpStatusCode.Unauthorized);
        await using var collector = Collector();
        Record(collector);

        await ReportOnTheInitialFlushAsync(ShortestFirstPause);

        _loggerFactory.Logger.Entries.ShouldContain(entry => entry.Level == LogLevel.Warning && entry.EventId.Id == 2);
    }

    [Fact]
    public async Task PausesAfterA404AsItDoesAfterA401()
    {
        _server.Replies(HttpStatusCode.NotFound);
        await using var collector = Collector();
        Record(collector);

        await ReportOnTheInitialFlushAsync(ShortestFirstPause);

        Warnings().ShouldBe(["A telemetry report was rejected with status 404. Telemetry is paused for 30 seconds."]);
    }

    [Fact]
    public async Task PausesUpToTheWholeStepOfTheSchedule()
    {
        _server.Replies(HttpStatusCode.Unauthorized);
        await using var collector = Collector(RandomFractionOfTheLongestPause);
        Record(collector);

        await ReportOnTheInitialFlushAsync(LongestFirstPause);

        Warnings().ShouldBe(["A telemetry report was rejected with status 401. Telemetry is paused for 1 minute."]);
    }

    [Fact]
    public async Task PausesForAMinuteAfterASecondRejectedReportInARow()
    {
        _server.Replies(HttpStatusCode.Unauthorized);
        _server.Replies(HttpStatusCode.Unauthorized);
        await using var collector = Collector();
        Record(collector);
        await ReportOnTheInitialFlushAsync(ShortestFirstPause);
        await EndThePauseAsync(ShortestFirstPause);

        Record(collector);
        _clock.Advance(FlushInterval);
        await _clock.UntilWaitingForAsync(ShortestSecondPause);

        Warnings().ShouldBe([
            "A telemetry report was rejected with status 401. Telemetry is paused for 30 seconds.",
            "A telemetry report was rejected with status 401. Telemetry is paused for 1 minute.",
        ]);
    }

    [Fact]
    public async Task SendsNoReportDuringTheLongerPauseAfterASecondRejectedReportInARow()
    {
        _server.Replies(HttpStatusCode.Unauthorized);
        _server.Replies(HttpStatusCode.Unauthorized);
        await using var collector = Collector();
        Record(collector);
        await ReportOnTheInitialFlushAsync(ShortestFirstPause);
        await EndThePauseAsync(ShortestFirstPause);
        Record(collector);
        _clock.Advance(FlushInterval);
        await _clock.UntilWaitingForAsync(ShortestSecondPause);
        Record(collector, "evaluated-during-the-second-pause");

        _clock.Advance(ShortestSecondPause - OneMillisecond);

        _server.Requests.ShouldBe(2);
    }

    [Fact]
    public async Task StartsWithTheShortestPauseAgainAfterAnAcceptedReport()
    {
        _server.Replies(HttpStatusCode.Unauthorized);
        await using var collector = Collector();
        Record(collector);
        await ReportOnTheInitialFlushAsync(ShortestFirstPause);
        await EndThePauseAsync(ShortestFirstPause);
        Record(collector);
        await FlushOnTheIntervalAsync(2);

        _server.Replies(HttpStatusCode.Unauthorized);
        Record(collector);
        _clock.Advance(FlushInterval);
        await _clock.UntilWaitingForAsync(ShortestFirstPause);

        Warnings().ShouldBe([
            "A telemetry report was rejected with status 401. Telemetry is paused for 30 seconds.",
            "A telemetry report was rejected with status 401. Telemetry is paused for 30 seconds.",
        ]);
    }

    [Fact]
    public async Task KeepsTheLongerPauseForARejectionThatFollowsA500()
    {
        _server.Replies(HttpStatusCode.Unauthorized);
        _server.Replies(HttpStatusCode.InternalServerError);
        _server.Replies(HttpStatusCode.Unauthorized);
        await using var collector = Collector();
        Record(collector);
        await ReportOnTheInitialFlushAsync(ShortestFirstPause);
        await EndThePauseAsync(ShortestFirstPause);
        Record(collector);
        await FlushOnTheIntervalAsync(2);

        Record(collector);
        _clock.Advance(FlushInterval);
        await _clock.UntilWaitingForAsync(ShortestSecondPause);

        Warnings()[^1].ShouldBe("A telemetry report was rejected with status 401. Telemetry is paused for 1 minute.");
    }

    [Fact]
    public async Task KeepsTheCountOfRejectedReportsAcrossAFlushWithNothingToReport()
    {
        _server.Replies(HttpStatusCode.Unauthorized);
        _server.Replies(HttpStatusCode.Unauthorized);
        await using var collector = Collector();
        Record(collector);
        await ReportOnTheInitialFlushAsync(ShortestFirstPause);
        await EndThePauseAsync(ShortestFirstPause);
        _clock.Advance(FlushInterval);
        await _clock.UntilWaitingForAsync(FlushInterval);

        Record(collector);
        _clock.Advance(FlushInterval);
        await _clock.UntilWaitingForAsync(ShortestSecondPause);

        Warnings().ShouldBe([
            "A telemetry report was rejected with status 401. Telemetry is paused for 30 seconds.",
            "A telemetry report was rejected with status 401. Telemetry is paused for 1 minute.",
        ]);
    }

    [Fact]
    public async Task SendsNoReportForAFlushAskedForDuringThePause()
    {
        _server.Replies(HttpStatusCode.Unauthorized);
        await using var collector = Collector();
        Record(collector);
        await ReportOnTheInitialFlushAsync(ShortestFirstPause);
        Record(collector);

        await collector.FlushAsync(TestContext.Current.CancellationToken);

        _server.Requests.ShouldBe(1);
    }

    [Fact]
    public async Task KeepsThePauseWhenAFlushIsAskedForDuringIt()
    {
        _server.Replies(HttpStatusCode.Unauthorized);
        await using var collector = Collector();
        Record(collector);
        await ReportOnTheInitialFlushAsync(ShortestFirstPause);
        await collector.FlushAsync(TestContext.Current.CancellationToken);

        await EndThePauseAsync(ShortestFirstPause);
        Record(collector);
        await FlushOnTheIntervalAsync(2);

        _server.Requests.ShouldBe(2);
    }

    [Fact]
    public async Task SendsNoReportWhenItIsClosedDuringThePause()
    {
        _server.Replies(HttpStatusCode.Unauthorized);
        var collector = Collector();
        Record(collector);
        await ReportOnTheInitialFlushAsync(ShortestFirstPause);
        Record(collector);

        await collector.DisposeAsync();

        _server.Requests.ShouldBe(1);
    }

    [Fact]
    public async Task LeavesNothingWaitingWhenItIsClosedDuringThePause()
    {
        _server.Replies(HttpStatusCode.Unauthorized);
        var collector = Collector();
        Record(collector);
        await ReportOnTheInitialFlushAsync(ShortestFirstPause);

        await collector.DisposeAsync();

        _clock.PendingWaits.ShouldBeEmpty();
    }

    [Fact]
    public async Task LogsARepeatedInvalidKindOnceDuringThePause()
    {
        _server.Replies(HttpStatusCode.Unauthorized);
        await using var collector = Collector();
        Record(collector);
        await ReportOnTheInitialFlushAsync(ShortestFirstPause);

        var first = collector.RecordInvalidContext("Tenant");
        var repeated = collector.RecordInvalidContext("Tenant");

        first.ShouldBe(InvalidContextLogging.LogKind);
        repeated.ShouldBe(InvalidContextLogging.Silent);
    }

    [Fact]
    public async Task LogsARepeatedInvalidKindAgainOnceThePauseIsOver()
    {
        _server.Replies(HttpStatusCode.Unauthorized);
        await using var collector = Collector();
        Record(collector);
        await ReportOnTheInitialFlushAsync(ShortestFirstPause);
        collector.RecordInvalidContext("Tenant");

        await EndThePauseAsync(ShortestFirstPause);

        collector.RecordInvalidContext("Tenant").ShouldBe(InvalidContextLogging.LogKind);
    }

    [Fact]
    public async Task BeginsNoPauseWhenTheReportSentOnCloseIsRejected()
    {
        _server.Replies(HttpStatusCode.Unauthorized);
        var collector = Collector();
        Record(collector);

        await collector.DisposeAsync();

        _clock.PendingWaits.ShouldBeEmpty();
    }

    [Fact]
    public async Task LogsAWarningNamingTheRejectionWhenTheReportSentOnCloseIsRejected()
    {
        _server.Replies(HttpStatusCode.Unauthorized);
        var collector = Collector();
        Record(collector);

        await collector.DisposeAsync();

        Warnings().ShouldBe(["A telemetry report was rejected with status 401."]);
    }

    [Fact]
    public async Task BeginsNoPauseWhenTheRejectionArrivesAfterClose()
    {
        var collector = Collector();

        await CloseWithARejectedReportInFlightAsync(collector);

        _clock.PendingWaits.ShouldBeEmpty();
    }

    [Fact]
    public async Task LogsAWarningNamingTheRejectionWhenItArrivesAfterClose()
    {
        var collector = Collector();

        await CloseWithARejectedReportInFlightAsync(collector);

        Warnings().ShouldBe(["A telemetry report was rejected with status 401."]);
    }

    [Fact]
    public async Task KeepsCollectingEventsAfterA500Response()
    {
        _server.Replies(HttpStatusCode.InternalServerError);
        await using var collector = Collector();
        Record(collector);
        await ReportOnTheInitialFlushAsync(FlushInterval);

        Record(collector, "evaluated-after-the-500");
        await FlushOnTheIntervalAsync(2);

        EvaluatedKeysOf(_server.Bodies[^1]).ShouldBe(["evaluated-after-the-500"]);
    }

    public void Dispose() => _server.Dispose();

    private TelemetryCollector Collector(
        double randomFraction = RandomFractionOfTheShortestPause, int eventQueueLimit = 5_000) =>
        new(new TelemetryCollectorOptions("sdk-key", _server.BaseUrl, SdkIdentity.ServerSdk, _loggerFactory)
        {
            FlushInterval = FlushInterval,
            EventQueueLimit = eventQueueLimit,
            Wait = _clock.Wait,
            RandomFraction = () => randomFraction,
        });

    private async Task ReportOnTheInitialFlushAsync(TimeSpan nextWait)
    {
        await _clock.UntilWaitingForAsync(InitialFlush);
        _clock.Advance(InitialFlush);
        await _clock.UntilWaitingForAsync(nextWait);
    }

    private async Task EndThePauseAsync(TimeSpan restOfThePause)
    {
        _clock.Advance(restOfThePause);
        await _clock.UntilWaitingForAsync(FlushInterval);
    }

    private async Task FlushOnTheIntervalAsync(int reportsExpected)
    {
        _clock.Advance(FlushInterval);
        await WaitUntilAsync(() => _server.Requests >= reportsExpected);
        await _clock.UntilWaitingForAsync(FlushInterval);
    }

    private async Task PauseAfterAnEvaluationDuringTheRejectedReportAsync(TelemetryCollector collector)
    {
        _server.Replies(HttpStatusCode.Unauthorized);
        _server.ReplyDelay = TimeSpan.FromMilliseconds(300);
        Record(collector);
        await _clock.UntilWaitingForAsync(InitialFlush);
        _clock.Advance(InitialFlush);
        await WaitUntilAsync(() => _server.Requests == 1);
        Record(collector, "evaluated-while-in-flight", new Context { Id = "seen-while-in-flight" });
        await _clock.UntilWaitingForAsync(ShortestFirstPause);
        _server.ReplyDelay = TimeSpan.Zero;
        await EndThePauseAsync(ShortestFirstPause);
    }

    private async Task CloseWithARejectedReportInFlightAsync(TelemetryCollector collector)
    {
        _server.Replies(HttpStatusCode.Unauthorized);
        _server.ReplyDelay = TimeSpan.FromMilliseconds(300);
        Record(collector);
        var flushing = collector.FlushAsync(TestContext.Current.CancellationToken);
        await WaitUntilAsync(() => _server.Requests == 1);

        await collector.DisposeAsync();
        await flushing;
    }

    private static void Record(TelemetryCollector collector, string key = "my-config", Context? context = null) =>
        collector.Record(key, "default", "hello", false, EvaluationReason.FoundMatch, context, null, null, null, null, null);

    private List<string> Warnings() =>
        [.. _loggerFactory.Logger.Entries.Where(entry => entry.Level == LogLevel.Warning).Select(entry => entry.Message)];

    private static string?[] EvaluatedKeysOf(string body) =>
        [.. JsonDocument.Parse(body).RootElement.GetProperty("aggregatedEvents").GetProperty("evaluatedConfig")
            .EnumerateArray().Select(entry => entry.GetProperty("event").GetProperty("key").GetString())];

    private static string?[] CapturedContextIdentifiersOf(string body) =>
        [.. JsonDocument.Parse(body).RootElement.GetProperty("discreteEvents").GetProperty("capturedContexts")
            .EnumerateArray().Select(context => context.GetProperty("id").GetString())];

    private static JsonElement[] InvalidContextsOf(string body) =>
        [.. JsonDocument.Parse(body).RootElement.GetProperty("aggregatedEvents").GetProperty("invalidContext").EnumerateArray()];

    private static int DroppedEvaluationsOf(string body) =>
        JsonDocument.Parse(body).RootElement.GetProperty("droppedEvents").GetProperty("evaluatedConfig").GetInt32();

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var attempt = 0; attempt < 500 && !condition(); attempt++)
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }
}
