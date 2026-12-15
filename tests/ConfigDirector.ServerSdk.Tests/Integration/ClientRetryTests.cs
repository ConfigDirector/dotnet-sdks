using System.Net;
using ConfigDirector.Telemetry;
using ConfigDirector.Transport;
using Microsoft.Extensions.Logging;

namespace ConfigDirector.Tests.Integration;

public sealed class ClientRetryTests : IDisposable
{
    private const string StreamPath = "/server/sse/v1";
    private const string PollingPath = "/server/polling/v1";
    private const string TelemetryPath = "/server/telemetry/v1";

    private static readonly double RandomFractionOfTheLongestWait = Math.BitDecrement(1.0);
    private static readonly TimeSpan ShortestFirstRejectionWait = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ShortestSecondRejectionWait = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan ShortestThirdRejectionWait = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan PollingInterval = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan LongestSecondRejectionWait = TimeSpan.FromMilliseconds(119_999);
    private static readonly TimeSpan InitialTelemetryFlush = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan TelemetryFlushInterval = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan OneMillisecond = TimeSpan.FromMilliseconds(1);

    private readonly SdkServer _server = new();
    private readonly CapturingLoggerFactory _loggerFactory = new();
    private readonly ControlledClock _clock = new();

    [Fact]
    public async Task BecomesReadyOnTheRetryAfterItsServerSdkKeyWasRejected()
    {
        _server.Replies(HttpStatusCode.Unauthorized);
        await using var client = StreamingClient();
        await client.InitializeAsync(TestContext.Current.CancellationToken);
        client.IsReady.ShouldBeFalse();
        await _clock.UntilWaitingForAsync(ShortestFirstRejectionWait);

        _clock.Advance(ShortestFirstRejectionWait);

        await WaitUntilAsync(() => client.IsReady);
        client.IsReady.ShouldBeTrue();
        client.GetValue("integer-config", 7).ShouldBe(25);
    }

    [Fact]
    public async Task RaisesClientReadyOnceWhenTheRetryIsAcceptedAfterItsServerSdkKeyWasRejected()
    {
        _server.Replies(HttpStatusCode.Unauthorized);
        await using var client = StreamingClient();
        var readyEvents = 0;
        client.ClientReady += (_, _) => Interlocked.Increment(ref readyEvents);
        await client.InitializeAsync(TestContext.Current.CancellationToken);
        await _clock.UntilWaitingForAsync(ShortestFirstRejectionWait);

        _clock.Advance(ShortestFirstRejectionWait);

        await WaitUntilAsync(() => readyEvents > 0);
        readyEvents.ShouldBe(1);
    }

    [Fact]
    public async Task SendsARequestAtOnceWhenInitializeIsCalledAgainAfterItsServerSdkKeyWasRejected()
    {
        _server.Replies(HttpStatusCode.Unauthorized);
        _server.Replies(HttpStatusCode.Unauthorized);
        await using var client = StreamingClient();
        await client.InitializeAsync(TestContext.Current.CancellationToken);

        await client.InitializeAsync(TestContext.Current.CancellationToken);

        RequestsTo(StreamPath).ShouldBe(2);
        InitializationFailures().ShouldBe([
            "Connection failed with status: 401. The client will try again in 30 seconds.",
            "Connection failed with status: 401. The client will try again in 1 minute.",
        ]);
    }

    [Fact]
    public async Task LogsTheRejectionInFullOnceWhileItsServerSdkKeyKeepsBeingRejected()
    {
        _server.Replies(HttpStatusCode.Unauthorized);
        _server.Replies(HttpStatusCode.Unauthorized);
        _server.Replies(HttpStatusCode.Unauthorized);
        await using var client = StreamingClient();
        await client.InitializeAsync(TestContext.Current.CancellationToken);
        await _clock.UntilWaitingForAsync(ShortestFirstRejectionWait);

        _clock.Advance(ShortestFirstRejectionWait);
        await _clock.UntilWaitingForAsync(ShortestSecondRejectionWait);
        _clock.Advance(ShortestSecondRejectionWait);
        await _clock.UntilWaitingForAsync(ShortestThirdRejectionWait);

        RequestsTo(StreamPath).ShouldBe(3);
        ErrorEventIds().ShouldBe([6, 8]);
    }

    [Fact]
    public async Task LogsAnErrorNamingTheStatusAndTheNextWaitWhenItsServerSdkKeyIsRejected()
    {
        _server.Replies(HttpStatusCode.Unauthorized);
        await using var client = StreamingClient();

        await client.InitializeAsync(TestContext.Current.CancellationToken);

        InitializationFailures().ShouldBe(["Connection failed with status: 401. The client will try again in 30 seconds."]);
    }

    [Fact]
    public async Task SendsNoThirdPollBeforeTheRejectionWaitLongerThanItsIntervalIsOver()
    {
        await using var client = await PollingClientWhoseFirstTwoPollsAreRejectedAsync();

        _clock.Advance(LongestSecondRejectionWait - OneMillisecond);

        RequestsTo(PollingPath).ShouldBe(2);
    }

    [Fact]
    public async Task SendsTheThirdPollWhenTheRejectionWaitIsOver()
    {
        await using var client = await PollingClientWhoseFirstTwoPollsAreRejectedAsync();

        _clock.Advance(LongestSecondRejectionWait);

        await WaitUntilAsync(() => RequestsTo(PollingPath) == 3);
        RequestsTo(PollingPath).ShouldBe(3);
    }

    [Fact]
    public async Task IsReadyOnceTheThirdPollIsAccepted()
    {
        await using var client = await PollingClientWhoseFirstTwoPollsAreRejectedAsync();

        _clock.Advance(LongestSecondRejectionWait);

        await WaitUntilAsync(() => client.IsReady);
        client.IsReady.ShouldBeTrue();
    }

    [Fact]
    public async Task ServesTheValuesOfTheAcceptedPoll()
    {
        await using var client = await PollingClientWhoseFirstTwoPollsAreRejectedAsync();

        _clock.Advance(LongestSecondRejectionWait);

        await WaitUntilAsync(() => client.IsReady);
        client.GetValue("integer-config", 7).ShouldBe(25);
    }

    [Fact]
    public async Task PollsAtOnceWhenInitializeIsCalledAgainAfterARejectedPoll()
    {
        _server.Replies(HttpStatusCode.NotFound, "Not Found");
        await using var client = PollingClient(randomFraction: 0);
        await client.InitializeAsync(TestContext.Current.CancellationToken);

        await client.InitializeAsync(TestContext.Current.CancellationToken);

        RequestsTo(PollingPath).ShouldBe(2);
        client.GetValue("integer-config", 7).ShouldBe(25);
    }

    [Fact]
    public async Task StaysReadyWhenATelemetryReportIsRejected()
    {
        await using var client = ClientReportingTelemetryOnTheControlledClock();
        await client.InitializeAsync(TestContext.Current.CancellationToken);
        _server.Replies(HttpStatusCode.Unauthorized);
        client.GetValue("integer-config", 7, new Context { Id = "42" });

        await RejectTheFirstTelemetryReportAsync();

        client.IsReady.ShouldBeTrue();
    }

    [Fact]
    public async Task LogsNoErrorWhenATelemetryReportIsRejected()
    {
        await using var client = ClientReportingTelemetryOnTheControlledClock();
        await client.InitializeAsync(TestContext.Current.CancellationToken);
        _server.Replies(HttpStatusCode.Unauthorized);
        client.GetValue("integer-config", 7, new Context { Id = "42" });

        await RejectTheFirstTelemetryReportAsync();

        RequestsTo(TelemetryPath).ShouldBe(1);
        ErrorEventIds().ShouldBeEmpty();
    }

    [Fact]
    public async Task ReportsTelemetryAfterARejectedPoll()
    {
        _server.Replies(HttpStatusCode.Unauthorized);
        await using var client = PollingClientReportingTelemetryOnTheControlledClock();
        await client.InitializeAsync(TestContext.Current.CancellationToken);
        client.GetValue("integer-config", 7, new Context { Id = "42" });
        await _clock.UntilWaitingForAsync(InitialTelemetryFlush);

        _clock.Advance(InitialTelemetryFlush);

        await WaitUntilAsync(() => RequestsTo(TelemetryPath) == 1);
        RequestsTo(TelemetryPath).ShouldBe(1);
    }

    [Fact]
    public async Task LogsARepeatedInvalidKindOnceDuringATelemetryPause()
    {
        await using var client = ClientReportingTelemetryOnTheControlledClock();
        await client.InitializeAsync(TestContext.Current.CancellationToken);
        _server.Replies(HttpStatusCode.Unauthorized);
        client.GetValue("integer-config", 7, new Context { Id = "42" });
        await RejectTheFirstTelemetryReportAsync();

        client.GetValue("integer-config", 7, new Context { Id = "42", Kind = "Tenant" });
        _clock.Advance(ShortestFirstRejectionWait - OneMillisecond);
        client.GetValue("integer-config", 7, new Context { Id = "42", Kind = "Tenant" });

        InvalidContextKindErrors().ShouldBe(1);
    }

    [Fact]
    public async Task LogsARepeatedInvalidKindAgainOnceTheTelemetryPauseIsOver()
    {
        await using var client = ClientReportingTelemetryOnTheControlledClock();
        await client.InitializeAsync(TestContext.Current.CancellationToken);
        _server.Replies(HttpStatusCode.Unauthorized);
        client.GetValue("integer-config", 7, new Context { Id = "42" });
        await RejectTheFirstTelemetryReportAsync();

        client.GetValue("integer-config", 7, new Context { Id = "42", Kind = "Tenant" });
        _clock.Advance(ShortestFirstRejectionWait);
        await _clock.UntilWaitingForAsync(TelemetryFlushInterval);
        client.GetValue("integer-config", 7, new Context { Id = "42", Kind = "Tenant" });

        InvalidContextKindErrors().ShouldBe(2);
    }

    public void Dispose() => _server.Dispose();

    private ConfigDirectorClient StreamingClient() =>
        Client(new ConfigDirectorClientOptions(), TransportOnTheControlledClock(randomFraction: 0), RealTimeTelemetry);

    private ConfigDirectorClient PollingClient(double randomFraction) =>
        Client(PollingOptions(), TransportOnTheControlledClock(randomFraction), RealTimeTelemetry);

    private ConfigDirectorClient PollingClientReportingTelemetryOnTheControlledClock()
    {
        var options = PollingOptions();
        options.Telemetry.FlushInterval = TelemetryFlushInterval;
        return Client(options, TransportOnTheControlledClock(randomFraction: 0), TelemetryOnTheControlledClock);
    }

    private ConfigDirectorClient ClientReportingTelemetryOnTheControlledClock()
    {
        var options = new ConfigDirectorClientOptions { Telemetry = { FlushInterval = TelemetryFlushInterval } };
        return Client(options, TransportFactory.Create, TelemetryOnTheControlledClock);
    }

    private static ConfigDirectorClientOptions PollingOptions() =>
        new() { Connection = { Mode = ConnectionMode.Polling, PollingInterval = PollingInterval } };

    private ConfigDirectorClient Client(
        ConfigDirectorClientOptions options,
        Func<LiveConnectionMode, TransportOptions, ITransport> buildTransport,
        Func<TelemetryCollectorOptions, ITelemetryCollector> buildTelemetry)
    {
        options.LoggerFactory = _loggerFactory;
        _server.Attach(options);
        return new ConfigDirectorClient("server-sdk-key", options, SdkIdentity.ServerSdk, buildTransport, buildTelemetry);
    }

    private Func<LiveConnectionMode, TransportOptions, ITransport> TransportOnTheControlledClock(double randomFraction) =>
        (mode, options) => TransportFactory.Create(mode, options with { Wait = _clock.Wait, RandomFraction = () => randomFraction });

    private ITelemetryCollector TelemetryOnTheControlledClock(TelemetryCollectorOptions options) =>
        new TelemetryCollector(options with { Wait = _clock.Wait, RandomFraction = () => 0 });

    private static ITelemetryCollector RealTimeTelemetry(TelemetryCollectorOptions options) =>
        new TelemetryCollector(options);

    private async Task<ConfigDirectorClient> PollingClientWhoseFirstTwoPollsAreRejectedAsync()
    {
        _server.Replies(HttpStatusCode.NotFound, "Not Found");
        _server.Replies(HttpStatusCode.NotFound, "Not Found");
        var client = PollingClient(RandomFractionOfTheLongestWait);
        await client.InitializeAsync(TestContext.Current.CancellationToken);
        await _clock.UntilWaitingForAsync(PollingInterval);
        _clock.Advance(PollingInterval);
        await _clock.UntilWaitingForAsync(LongestSecondRejectionWait);
        return client;
    }

    private async Task RejectTheFirstTelemetryReportAsync()
    {
        await _clock.UntilWaitingForAsync(InitialTelemetryFlush);
        _clock.Advance(InitialTelemetryFlush);
        await _clock.UntilWaitingForAsync(ShortestFirstRejectionWait);
    }

    private int RequestsTo(string path) => _server.Paths.Count(requested => requested == path);

    private List<string?> InitializationFailures() =>
        [.. _loggerFactory.Logger.Entries.Where(entry => entry.EventId.Name == "InitializationFailed").Select(entry => entry.Error?.Message)];

    private List<int> ErrorEventIds() =>
        [.. _loggerFactory.Logger.Entries.Where(entry => entry.Level == LogLevel.Error).Select(entry => entry.EventId.Id)];

    private int InvalidContextKindErrors() =>
        _loggerFactory.Logger.Entries.Count(entry => entry.EventId.Name == "InvalidContextKind");

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var attempt = 0; attempt < 500 && !condition(); attempt++)
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }
}
