using System.Net;
using ConfigDirector.Tests.Integration;
using ConfigDirector.Transport;
using Microsoft.Extensions.Logging;

namespace ConfigDirector.Tests.Transport;

public sealed class StreamingTransportRetryTests : IDisposable
{
    private const string StreamPath = "/server/sse/v1";
    private const double RandomFractionOfTheShortestWait = 0;

    private static readonly double RandomFractionOfTheLongestWait = Math.BitDecrement(1.0);
    private static readonly TimeSpan ShortestFirstRejectionWait = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan LongestFirstRejectionWait = TimeSpan.FromMilliseconds(59_999);
    private static readonly TimeSpan ShortestSecondRejectionWait = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan ShortestThirdRejectionWait = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan ShortestFirstReconnectWait = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan LongestFirstReconnectWait = TimeSpan.FromMilliseconds(1_999);
    private static readonly TimeSpan ShortestSecondReconnectWait = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan OneMillisecond = TimeSpan.FromMilliseconds(1);
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromMilliseconds(50);
    private static readonly TimeSpan AnswerDelayPastTheConnectTimeout = TimeSpan.FromMilliseconds(200);

    private readonly SdkServer _server = new();
    private readonly CapturingLoggerFactory _loggerFactory = new();
    private readonly ControlledClock _clock = new();
    private readonly CancellationTokenSource _endOfPatience = new(SdkServer.PatientTimeout);
    private int _bundlesApplied;

    [Fact]
    public async Task ConnectsOnTheRetryOnceTheRejectionWaitHasPassed()
    {
        _server.Replies(HttpStatusCode.Unauthorized);
        await using var transport = Transport();
        await ConnectRejectedAsync(transport);
        await _clock.UntilWaitingForAsync(ShortestFirstRejectionWait);

        _clock.Advance(ShortestFirstRejectionWait);

        await WaitUntilAsync(() => _bundlesApplied == 1);
        _bundlesApplied.ShouldBe(1);
    }

    [Fact]
    public async Task DoesNotRetryBeforeTheShortestWaitOfTheFirstStep()
    {
        _server.Replies(HttpStatusCode.Unauthorized);
        await using var transport = Transport();
        await ConnectRejectedAsync(transport);
        await _clock.UntilWaitingForAsync(ShortestFirstRejectionWait);

        _clock.Advance(ShortestFirstRejectionWait - OneMillisecond);

        StreamRequests().ShouldBe(1);
    }

    [Fact]
    public async Task DoesNotRetryBeforeTheLongestWaitOfTheFirstStepWhenTheSpreadLandsThere()
    {
        _server.Replies(HttpStatusCode.Unauthorized);
        await using var transport = Transport(RandomFractionOfTheLongestWait);
        await ConnectRejectedAsync(transport);
        await _clock.UntilWaitingForAsync(LongestFirstRejectionWait);

        _clock.Advance(LongestFirstRejectionWait - OneMillisecond);

        StreamRequests().ShouldBe(1);
    }

    [Fact]
    public async Task WaitsTheSecondStepAfterASecondRejectionInARow()
    {
        _server.Replies(HttpStatusCode.Unauthorized);
        _server.Replies(HttpStatusCode.Unauthorized);
        await using var transport = Transport();
        await ConnectRejectedAsync(transport);
        await _clock.UntilWaitingForAsync(ShortestFirstRejectionWait);

        _clock.Advance(ShortestFirstRejectionWait);

        await _clock.UntilWaitingForAsync(ShortestSecondRejectionWait);

        _clock.PendingWaits.ShouldBe([ShortestSecondRejectionWait]);
    }

    [Fact]
    public async Task NamesTheStatusAndTheNextWaitInTheError()
    {
        _server.Replies(HttpStatusCode.Unauthorized);
        await using var transport = Transport();

        var error = await ConnectRejectedAsync(transport);

        error.Message.ShouldBe("Connection failed with status: 401. The client will try again in 30 seconds.");
    }

    [Fact]
    public async Task CarriesTheStatusOnTheErrorOfARejectedConnect()
    {
        _server.Replies(HttpStatusCode.Unauthorized);
        await using var transport = Transport();

        var error = await ConnectRejectedAsync(transport);

        error.Status.ShouldBe(401);
    }

    [Fact]
    public async Task LogsTheFirstRejectionOfTheRunAsAnErrorUnderEventId6()
    {
        _server.Replies(HttpStatusCode.Unauthorized);
        await using var transport = Transport();

        await ConnectRejectedAsync(transport);

        Errors().ShouldBe([(6, "Connection failed with status: 401. The client will try again in 30 seconds.")]);
    }

    [Fact]
    public async Task LogsOneErrorForARunOfRejections()
    {
        _server.Replies(HttpStatusCode.Unauthorized);
        _server.Replies(HttpStatusCode.Unauthorized);
        _server.Replies(HttpStatusCode.Unauthorized);
        await using var transport = Transport();
        await ConnectRejectedAsync(transport);
        await _clock.UntilWaitingForAsync(ShortestFirstRejectionWait);
        _clock.Advance(ShortestFirstRejectionWait);
        await _clock.UntilWaitingForAsync(ShortestSecondRejectionWait);

        _clock.Advance(ShortestSecondRejectionWait);
        await _clock.UntilWaitingForAsync(ShortestThirdRejectionWait);

        Errors().Count.ShouldBe(1);
    }

    [Fact]
    public async Task LogsOneWarningNamingTheStatusAndTheNextWaitForALaterRejectionOfTheRun()
    {
        _server.Replies(HttpStatusCode.Unauthorized);
        _server.Replies(HttpStatusCode.Unauthorized);
        await using var transport = Transport();
        await ConnectRejectedAsync(transport);
        await _clock.UntilWaitingForAsync(ShortestFirstRejectionWait);

        _clock.Advance(ShortestFirstRejectionWait);
        await _clock.UntilWaitingForAsync(ShortestSecondRejectionWait);

        Warnings().ShouldBe([(9, "Connection failed with status: 401 again. The client will try again in 1 minute.")]);
    }

    [Fact]
    public async Task LogsAnErrorAgainForARejectionThatFollowsAConnection()
    {
        _server.Replies(HttpStatusCode.Unauthorized);
        await using var transport = Transport();
        await ConnectRejectedAsync(transport);
        await _clock.UntilWaitingForAsync(ShortestFirstRejectionWait);
        _clock.Advance(ShortestFirstRejectionWait);
        await WaitUntilAsync(() => _bundlesApplied == 1);
        _server.Replies(HttpStatusCode.Unauthorized);

        await DropTheConnectionThenRejectTheReconnectAsync();

        Errors().ShouldBe([
            (6, "Connection failed with status: 401. The client will try again in 30 seconds."),
            (6, "Connection failed with status: 401. The client will try again in 30 seconds."),
        ]);
    }

    [Fact]
    public async Task StartsAtTheFirstStepAgainForARejectionThatFollowsAConnection()
    {
        _server.Replies(HttpStatusCode.Unauthorized);
        await using var transport = Transport();
        await ConnectRejectedAsync(transport);
        await _clock.UntilWaitingForAsync(ShortestFirstRejectionWait);
        _clock.Advance(ShortestFirstRejectionWait);
        await WaitUntilAsync(() => _bundlesApplied == 1);
        _server.Replies(HttpStatusCode.Unauthorized);

        await DropTheConnectionThenRejectTheReconnectAsync();

        _clock.PendingWaits.ShouldBe([ShortestFirstRejectionWait]);
    }

    [Fact]
    public async Task SendsARequestAtOnceWhenConnectIsCalledDuringTheWait()
    {
        _server.Replies(HttpStatusCode.Unauthorized);
        await using var transport = Transport();
        await ConnectRejectedAsync(transport);
        await _clock.UntilWaitingForAsync(ShortestFirstRejectionWait);

        await transport.ConnectAsync(_endOfPatience.Token);

        StreamRequests().ShouldBe(2);
        _bundlesApplied.ShouldBe(1);
    }

    [Fact]
    public async Task ReportsInFullARejectedConnectThatWasCalledDuringTheWait()
    {
        _server.Replies(HttpStatusCode.Unauthorized);
        _server.Replies(HttpStatusCode.Unauthorized);
        await using var transport = Transport();
        await ConnectRejectedAsync(transport);
        await _clock.UntilWaitingForAsync(ShortestFirstRejectionWait);

        var error = await ConnectRejectedAsync(transport);

        error.Message.ShouldBe("Connection failed with status: 401. The client will try again in 1 minute.");
        Errors().Count.ShouldBe(2);
    }

    [Fact]
    public async Task CountsARejectedConnectCalledDuringTheWaitAsTheNextRejectionOfTheRun()
    {
        _server.Replies(HttpStatusCode.Unauthorized);
        _server.Replies(HttpStatusCode.Unauthorized);
        await using var transport = Transport();
        await ConnectRejectedAsync(transport);
        await _clock.UntilWaitingForAsync(ShortestFirstRejectionWait);

        await ConnectRejectedAsync(transport);

        _clock.PendingWaits.ShouldBe([ShortestSecondRejectionWait]);
    }

    [Fact]
    public async Task ReportsInFullARejectedConnectWhoseAnswerArrivesAfterTheConnectTimeout()
    {
        _server.Replies(HttpStatusCode.Unauthorized);
        _server.Replies(HttpStatusCode.Unauthorized);
        await using var transport = Transport();
        await ConnectRejectedAsync(transport);
        await _clock.UntilWaitingForAsync(ShortestFirstRejectionWait);
        _server.ReplyDelay = AnswerDelayPastTheConnectTimeout;
        using var connectTimeout = new CancellationTokenSource(ConnectTimeout);

        await Should.ThrowAsync<OperationCanceledException>(transport.ConnectAsync(connectTimeout.Token));
        Errors().Count.ShouldBe(1);

        await WaitUntilAsync(() => Errors().Count == 2);

        Errors().ShouldBe([
            (6, "Connection failed with status: 401. The client will try again in 30 seconds."),
            (6, "Connection failed with status: 401. The client will try again in 1 minute."),
        ]);
    }

    [Fact]
    public async Task SendsNoFurtherRequestOnceItIsDisposedDuringTheWait()
    {
        _server.Replies(HttpStatusCode.Unauthorized);
        var transport = Transport();
        await ConnectRejectedAsync(transport);
        await _clock.UntilWaitingForAsync(ShortestFirstRejectionWait);

        await transport.DisposeAsync();

        _clock.PendingWaits.ShouldBeEmpty();
        StreamRequests().ShouldBe(1);
    }

    [Fact]
    public async Task DoesNotReconnectBeforeTheShortestWaitOfTheFirstStepAfterAFailureThatIsNotARejection()
    {
        _server.Replies(HttpStatusCode.ServiceUnavailable);
        await using var transport = Transport();
        _ = transport.ConnectAsync(TestContext.Current.CancellationToken);
        await _clock.UntilWaitingForAsync(ShortestFirstReconnectWait);

        _clock.Advance(ShortestFirstReconnectWait - OneMillisecond);

        StreamRequests().ShouldBe(1);
    }

    [Fact]
    public async Task DoesNotReconnectBeforeTheLongestWaitOfTheFirstStepWhenTheSpreadLandsThereAfterAFailureThatIsNotARejection()
    {
        _server.Replies(HttpStatusCode.ServiceUnavailable);
        await using var transport = Transport(RandomFractionOfTheLongestWait);
        _ = transport.ConnectAsync(TestContext.Current.CancellationToken);
        await _clock.UntilWaitingForAsync(LongestFirstReconnectWait);

        _clock.Advance(LongestFirstReconnectWait - OneMillisecond);

        StreamRequests().ShouldBe(1);
    }

    [Fact]
    public async Task WaitsTheSecondStepAfterASecondFailureInARowThatIsNotARejection()
    {
        _server.Replies(HttpStatusCode.ServiceUnavailable);
        _server.Replies(HttpStatusCode.ServiceUnavailable);
        await using var transport = Transport();
        _ = transport.ConnectAsync(TestContext.Current.CancellationToken);
        await _clock.UntilWaitingForAsync(ShortestFirstReconnectWait);

        _clock.Advance(ShortestFirstReconnectWait);

        await _clock.UntilWaitingForAsync(ShortestSecondReconnectWait);

        _clock.PendingWaits.ShouldBe([ShortestSecondReconnectWait]);
    }

    [Fact]
    public async Task LogsNoErrorAfterA503()
    {
        _server.Replies(HttpStatusCode.ServiceUnavailable);
        await using var transport = Transport();
        _ = transport.ConnectAsync(TestContext.Current.CancellationToken);

        await _clock.UntilWaitingForAsync(ShortestFirstReconnectWait);

        Errors().ShouldBeEmpty();
    }

    [Fact]
    public async Task WaitsTheReconnectScheduleAfterA429()
    {
        _server.Replies(HttpStatusCode.TooManyRequests);
        await using var transport = Transport();
        _ = transport.ConnectAsync(TestContext.Current.CancellationToken);

        await _clock.UntilWaitingForAsync(ShortestFirstReconnectWait);

        _clock.PendingWaits.ShouldBe([ShortestFirstReconnectWait]);
    }

    public void Dispose()
    {
        _endOfPatience.Dispose();
        _server.Dispose();
    }

    private StreamingTransport Transport(double randomFraction = RandomFractionOfTheShortestWait) =>
        new(new TransportOptions(
            "server-sdk-key", _server.BaseUrl, _ => Interlocked.Increment(ref _bundlesApplied), SdkIdentity.ServerSdk, _loggerFactory)
        {
            Wait = _clock.Wait,
            RandomFraction = () => randomFraction,
        });

    private async Task<ConfigDirectorConnectionException> ConnectRejectedAsync(StreamingTransport transport) =>
        await Should.ThrowAsync<ConfigDirectorConnectionException>(transport.ConnectAsync(_endOfPatience.Token));

    private async Task DropTheConnectionThenRejectTheReconnectAsync()
    {
        _server.EndStreams();
        await _clock.UntilWaitingForAsync(ShortestFirstReconnectWait);
        _clock.Advance(ShortestFirstReconnectWait);
        await _clock.UntilWaitingForAsync(ShortestFirstRejectionWait);
    }

    private int StreamRequests() => _server.Paths.Count(path => path == StreamPath);

    private List<(int EventId, string Message)> Errors() => EntriesAt(LogLevel.Error);

    private List<(int EventId, string Message)> Warnings() => EntriesAt(LogLevel.Warning);

    private List<(int EventId, string Message)> EntriesAt(LogLevel level) =>
        [.. _loggerFactory.Logger.Entries.Where(entry => entry.Level == level).Select(entry => (entry.EventId.Id, entry.Message))];

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var attempt = 0; attempt < 500 && !condition(); attempt++)
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }
}
