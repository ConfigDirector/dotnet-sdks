using System.Net;
using ConfigDirector.Tests.Integration;
using ConfigDirector.Transport;
using Microsoft.Extensions.Logging;

namespace ConfigDirector.Tests.Transport;

public sealed class PollingTransportRetryTests : IDisposable
{
    private const string ServerAnswer = "the server SDK key was revoked";

    private static readonly TimeSpan PollingInterval = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan PollingIntervalLongerThanTheRejectionWait = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan ShortestFirstRejectionWait = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ShortestSecondRejectionWait = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan OneMillisecond = TimeSpan.FromMilliseconds(1);
    private static readonly TimeSpan AnswerDelay = TimeSpan.FromMilliseconds(200);

    private readonly SdkServer _server = new();
    private readonly CapturingLoggerFactory _loggerFactory = new();
    private readonly ControlledClock _clock = new();
    private int _bundlesApplied;

    [Fact]
    public async Task NamesTheStatusTheServersAnswerAndTheNextWaitForARejectedConnect()
    {
        _server.Replies(HttpStatusCode.Unauthorized, ServerAnswer);
        await using var transport = Transport();

        var error = await ConnectRejectedAsync(transport);

        error.Message.ShouldBe(
            "Connection failed with status: 401 (the server SDK key was revoked). The client will try again in 30 seconds.");
    }

    [Fact]
    public async Task CarriesTheStatusOnTheErrorOfARejectedConnect()
    {
        _server.Replies(HttpStatusCode.Unauthorized, ServerAnswer);
        await using var transport = Transport();

        var error = await ConnectRejectedAsync(transport);

        error.Status.ShouldBe(401);
    }

    [Fact]
    public async Task LogsARejectedConnectAsAnErrorUnderEventId3()
    {
        _server.Replies(HttpStatusCode.Unauthorized, ServerAnswer);
        await using var transport = Transport();

        await ConnectRejectedAsync(transport);

        Errors().ShouldBe([(3,
            "Connection failed with status: 401 (the server SDK key was revoked). The client will try again in 30 seconds.")]);
    }

    [Fact]
    public async Task SendsNoPollWhileTheRejectionWaitLasts()
    {
        _server.Replies(HttpStatusCode.Unauthorized, ServerAnswer);
        await using var transport = Transport();
        await ConnectRejectedAsync(transport);
        await _clock.UntilWaitingForAsync(ShortestFirstRejectionWait);

        _clock.Advance(ShortestFirstRejectionWait - OneMillisecond);

        _server.Requests.ShouldBe(1);
    }

    [Fact]
    public async Task PollsAgainWhenTheRejectionWaitIsOver()
    {
        _server.Replies(HttpStatusCode.Unauthorized, ServerAnswer);
        await using var transport = Transport();
        await ConnectRejectedAsync(transport);
        await _clock.UntilWaitingForAsync(ShortestFirstRejectionWait);

        _clock.Advance(ShortestFirstRejectionWait);

        await WaitUntilAsync(() => _server.Requests == 2);
        _server.Requests.ShouldBe(2);
    }

    [Fact]
    public async Task DeliversTheConfigBundleOfThePollAcceptedAfterARejection()
    {
        _server.Replies(HttpStatusCode.Unauthorized, ServerAnswer);
        await using var transport = Transport();
        await ConnectRejectedAsync(transport);
        await _clock.UntilWaitingForAsync(ShortestFirstRejectionWait);

        _clock.Advance(ShortestFirstRejectionWait);

        await WaitUntilAsync(() => _bundlesApplied == 1);
        _bundlesApplied.ShouldBe(1);
    }

    [Fact]
    public async Task PollsOnItsIntervalAgainOnceAPollIsAccepted()
    {
        _server.Replies(HttpStatusCode.Unauthorized, ServerAnswer);
        await using var transport = Transport();
        await ConnectRejectedAsync(transport);
        await _clock.UntilWaitingForAsync(ShortestFirstRejectionWait);

        _clock.Advance(ShortestFirstRejectionWait);

        await _clock.UntilWaitingForAsync(PollingInterval);

        _clock.PendingWaits.ShouldBe([PollingInterval]);
    }

    [Fact]
    public async Task WaitsItsPollingIntervalWhenThatIsLongerThanTheRejectionWait()
    {
        _server.Replies(HttpStatusCode.Unauthorized, ServerAnswer);
        await using var transport = Transport(PollingIntervalLongerThanTheRejectionWait);

        await ConnectRejectedAsync(transport);

        await _clock.UntilWaitingForAsync(PollingIntervalLongerThanTheRejectionWait);

        _clock.PendingWaits.ShouldBe([PollingIntervalLongerThanTheRejectionWait]);
    }

    [Fact]
    public async Task WaitsTheSecondStepOfTheRejectionScheduleAfterTwoRejectionsInARow()
    {
        _server.Replies(HttpStatusCode.Unauthorized, ServerAnswer);
        _server.Replies(HttpStatusCode.Unauthorized, ServerAnswer);
        await using var transport = Transport();
        await ConnectRejectedAsync(transport);
        await _clock.UntilWaitingForAsync(ShortestFirstRejectionWait);

        _clock.Advance(ShortestFirstRejectionWait);

        await _clock.UntilWaitingForAsync(ShortestSecondRejectionWait);

        _clock.PendingWaits.ShouldBe([ShortestSecondRejectionWait]);
    }

    [Fact]
    public async Task StartsTheRejectionScheduleOverAfterAnAcceptedPoll()
    {
        _server.Replies(HttpStatusCode.Unauthorized, ServerAnswer);
        await using var transport = Transport();
        await ConnectRejectedAsync(transport);
        await _clock.UntilWaitingForAsync(ShortestFirstRejectionWait);
        _clock.Advance(ShortestFirstRejectionWait);
        await _clock.UntilWaitingForAsync(PollingInterval);
        _server.Replies(HttpStatusCode.Unauthorized, ServerAnswer);

        _clock.Advance(PollingInterval);

        await _clock.UntilWaitingForAsync(ShortestFirstRejectionWait);

        _clock.PendingWaits.ShouldBe([ShortestFirstRejectionWait]);
    }

    [Fact]
    public async Task KeepsTheCountOfRejectionsInARowAcrossAFailureThatIsNotARejection()
    {
        _server.Replies(HttpStatusCode.Unauthorized, ServerAnswer);
        _server.Replies(HttpStatusCode.ServiceUnavailable);
        _server.Replies(HttpStatusCode.Unauthorized, ServerAnswer);
        await using var transport = Transport();
        await ConnectRejectedAsync(transport);
        await _clock.UntilWaitingForAsync(ShortestFirstRejectionWait);
        _clock.Advance(ShortestFirstRejectionWait);
        await _clock.UntilWaitingForAsync(PollingInterval);

        _clock.Advance(PollingInterval);

        await _clock.UntilWaitingForAsync(ShortestSecondRejectionWait);

        _clock.PendingWaits.ShouldBe([ShortestSecondRejectionWait]);
    }

    [Fact]
    public async Task PollsOnItsIntervalAfterAFailureThatIsNotARejection()
    {
        _server.Replies(HttpStatusCode.Unauthorized, ServerAnswer);
        _server.Replies(HttpStatusCode.ServiceUnavailable);
        await using var transport = Transport();
        await ConnectRejectedAsync(transport);
        await _clock.UntilWaitingForAsync(ShortestFirstRejectionWait);

        _clock.Advance(ShortestFirstRejectionWait);

        await WaitUntilAsync(() => _server.Requests == 2);
        await _clock.UntilWaitingForAsync(PollingInterval);

        _clock.PendingWaits.ShouldBe([PollingInterval]);
    }

    [Fact]
    public async Task SendsNoPollAfterItIsDisposedDuringTheRejectionWait()
    {
        _server.Replies(HttpStatusCode.Unauthorized, ServerAnswer);
        var transport = Transport();
        await ConnectRejectedAsync(transport);
        await _clock.UntilWaitingForAsync(ShortestFirstRejectionWait);

        await transport.DisposeAsync();

        _clock.PendingWaits.ShouldBeEmpty();
        _server.Requests.ShouldBe(1);
    }

    [Fact]
    public async Task LogsAnErrorWhenAPollIsRejectedAfterAnAcceptedConnect()
    {
        await using var transport = Transport();
        await transport.ConnectAsync(TestContext.Current.CancellationToken);
        await _clock.UntilWaitingForAsync(PollingInterval);
        _server.Replies(HttpStatusCode.Unauthorized, ServerAnswer);

        _clock.Advance(PollingInterval);
        await _clock.UntilWaitingForAsync(ShortestFirstRejectionWait);

        Errors().ShouldBe([
            (3, "Connection failed with status: 401 (the server SDK key was revoked). The client will try again in 30 seconds."),
            (1, "A poll for config state failed."),
        ]);
    }

    [Fact]
    public async Task LogsOneWarningNamingTheNextWaitForALaterRejectionOfTheRun()
    {
        _server.Replies(HttpStatusCode.Unauthorized, ServerAnswer);
        _server.Replies(HttpStatusCode.Unauthorized, ServerAnswer);
        await using var transport = Transport();
        await ConnectRejectedAsync(transport);
        await _clock.UntilWaitingForAsync(ShortestFirstRejectionWait);

        _clock.Advance(ShortestFirstRejectionWait);
        await _clock.UntilWaitingForAsync(ShortestSecondRejectionWait);

        Warnings().ShouldBe([(4,
            "Connection failed with status: 401 (the server SDK key was revoked) again. The client will try again in 1 minute.")]);
    }

    [Fact]
    public async Task LogsNoErrorForALaterRejectionOfTheRun()
    {
        _server.Replies(HttpStatusCode.Unauthorized, ServerAnswer);
        _server.Replies(HttpStatusCode.Unauthorized, ServerAnswer);
        await using var transport = Transport();
        await ConnectRejectedAsync(transport);
        await _clock.UntilWaitingForAsync(ShortestFirstRejectionWait);

        _clock.Advance(ShortestFirstRejectionWait);
        await _clock.UntilWaitingForAsync(ShortestSecondRejectionWait);

        Errors().Count.ShouldBe(1);
    }

    [Fact]
    public async Task PollsAtOnceWhenConnectIsCalledDuringTheRejectionWait()
    {
        _server.Replies(HttpStatusCode.Unauthorized, ServerAnswer);
        await using var transport = Transport();
        await ConnectRejectedAsync(transport);
        await _clock.UntilWaitingForAsync(ShortestFirstRejectionWait);

        await transport.ConnectAsync(TestContext.Current.CancellationToken);

        _server.Requests.ShouldBe(2);
        _bundlesApplied.ShouldBe(1);
    }

    [Fact]
    public async Task ReportsAConnectRejectedDuringTheRejectionWaitInFull()
    {
        _server.Replies(HttpStatusCode.Unauthorized, ServerAnswer);
        _server.Replies(HttpStatusCode.Unauthorized, ServerAnswer);
        await using var transport = Transport();
        await ConnectRejectedAsync(transport);
        await _clock.UntilWaitingForAsync(ShortestFirstRejectionWait);

        var error = await ConnectRejectedAsync(transport);

        error.Message.ShouldBe(
            "Connection failed with status: 401 (the server SDK key was revoked). The client will try again in 1 minute.");
    }

    [Fact]
    public async Task LeavesOneScheduledPollAfterConnectIsCalledDuringTheRejectionWait()
    {
        _server.Replies(HttpStatusCode.Unauthorized, ServerAnswer);
        await using var transport = Transport();
        await ConnectRejectedAsync(transport);
        await _clock.UntilWaitingForAsync(ShortestFirstRejectionWait);

        await transport.ConnectAsync(TestContext.Current.CancellationToken);
        await _clock.UntilWaitingForAsync(PollingInterval);

        _clock.PendingWaits.ShouldBe([PollingInterval]);
    }

    [Fact]
    public async Task LeavesOneScheduledPollAfterConnectIsCalledAgainOnceConnected()
    {
        await using var transport = Transport();
        await transport.ConnectAsync(TestContext.Current.CancellationToken);
        await _clock.UntilWaitingForAsync(PollingInterval);

        await transport.ConnectAsync(TestContext.Current.CancellationToken);
        await _clock.UntilWaitingForAsync(PollingInterval);

        _clock.PendingWaits.ShouldBe([PollingInterval]);
    }

    [Fact]
    public async Task ReportsTheRejectionOfAConnectThatALaterConnectReplacedOnlyToItsCaller()
    {
        _server.Replies(HttpStatusCode.Unauthorized, ServerAnswer);
        _server.ReplyDelay = AnswerDelay;
        await using var transport = Transport();
        var replacedConnect = transport.ConnectAsync(TestContext.Current.CancellationToken);
        await WaitUntilAsync(() => _server.Paths.Count == 1);

        await transport.ConnectAsync(TestContext.Current.CancellationToken);
        var error = await Should.ThrowAsync<ConfigDirectorConnectionException>(replacedConnect);

        error.Message.ShouldBe("Connection failed with status: 401 (the server SDK key was revoked)");
        Errors().ShouldBeEmpty();
    }

    [Fact]
    public async Task SchedulesNoPollWhenItsIntervalIsZero()
    {
        _server.Replies(HttpStatusCode.Unauthorized, ServerAnswer);
        await using var transport = Transport(TimeSpan.Zero);

        await ConnectRejectedAsync(transport);

        _clock.PendingWaits.ShouldBeEmpty();
    }

    public void Dispose() => _server.Dispose();

    private PollingTransport Transport(TimeSpan? pollingInterval = null) =>
        new(
            new TransportOptions(
                "server-sdk-key", _server.BaseUrl, _ => Interlocked.Increment(ref _bundlesApplied), SdkIdentity.ServerSdk, _loggerFactory)
            {
                Wait = _clock.Wait,
                RandomFraction = () => 0,
            },
            pollingInterval ?? PollingInterval);

    private static async Task<ConfigDirectorConnectionException> ConnectRejectedAsync(PollingTransport transport) =>
        await Should.ThrowAsync<ConfigDirectorConnectionException>(
            transport.ConnectAsync(TestContext.Current.CancellationToken));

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
