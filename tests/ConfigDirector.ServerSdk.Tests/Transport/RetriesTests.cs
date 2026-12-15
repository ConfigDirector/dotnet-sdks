using ConfigDirector.Transport;

namespace ConfigDirector.Tests.Transport;

public class RetriesTests
{
    private const double RandomFractionOfTheShortestWait = 0;

    private static readonly double RandomFractionOfTheLongestWait = Math.BitDecrement(1.0);

    [Fact]
    public void ABadRequestIsARejection() => Retries.IsRejectionStatus(400).ShouldBeTrue();

    [Fact]
    public void AnUnauthorizedAnswerIsARejection() => Retries.IsRejectionStatus(401).ShouldBeTrue();

    [Fact]
    public void ANotFoundAnswerIsARejection() => Retries.IsRejectionStatus(404).ShouldBeTrue();

    [Fact]
    public void A499IsARejection() => Retries.IsRejectionStatus(499).ShouldBeTrue();

    [Fact]
    public void A429IsNotARejection() => Retries.IsRejectionStatus(429).ShouldBeFalse();

    [Fact]
    public void A500IsNotARejection() => Retries.IsRejectionStatus(500).ShouldBeFalse();

    [Fact]
    public void A200IsNotARejection() => Retries.IsRejectionStatus(200).ShouldBeFalse();

    [Fact]
    public void AnAttemptWithoutAStatusIsNotARejection() => Retries.IsRejectionStatus(null).ShouldBeFalse();

    [Fact]
    public void WaitsAtLeast30SecondsAfterTheFirstRejection() =>
        Rejection(0, RandomFractionOfTheShortestWait).Wait.ShouldBe(TimeSpan.FromMilliseconds(30_000));

    [Fact]
    public void WaitsUnder1MinuteAfterTheFirstRejection() =>
        Rejection(0, RandomFractionOfTheLongestWait).Wait.ShouldBe(TimeSpan.FromMilliseconds(59_999));

    [Fact]
    public void WaitsAtLeast1MinuteAfterTheSecondRejectionInARow() =>
        Rejection(1, RandomFractionOfTheShortestWait).Wait.ShouldBe(TimeSpan.FromMilliseconds(60_000));

    [Fact]
    public void WaitsUnder2MinutesAfterTheSecondRejectionInARow() =>
        Rejection(1, RandomFractionOfTheLongestWait).Wait.ShouldBe(TimeSpan.FromMilliseconds(119_999));

    [Fact]
    public void WaitsAtLeast2MinutesAfterTheThirdRejectionInARow() =>
        Rejection(2, RandomFractionOfTheShortestWait).Wait.ShouldBe(TimeSpan.FromMilliseconds(120_000));

    [Fact]
    public void WaitsUnder4MinutesAfterTheThirdRejectionInARow() =>
        Rejection(2, RandomFractionOfTheLongestWait).Wait.ShouldBe(TimeSpan.FromMilliseconds(239_999));

    [Fact]
    public void WaitsAtLeast4MinutesAfterTheFourthRejectionInARow() =>
        Rejection(3, RandomFractionOfTheShortestWait).Wait.ShouldBe(TimeSpan.FromMilliseconds(240_000));

    [Fact]
    public void WaitsUnder8MinutesAfterTheFourthRejectionInARow() =>
        Rejection(3, RandomFractionOfTheLongestWait).Wait.ShouldBe(TimeSpan.FromMilliseconds(479_999));

    [Fact]
    public void WaitsAtLeast8MinutesAfterTheFifthRejectionInARow() =>
        Rejection(4, RandomFractionOfTheShortestWait).Wait.ShouldBe(TimeSpan.FromMilliseconds(480_000));

    [Fact]
    public void WaitsUnder16MinutesAfterTheFifthRejectionInARow() =>
        Rejection(4, RandomFractionOfTheLongestWait).Wait.ShouldBe(TimeSpan.FromMilliseconds(959_999));

    [Fact]
    public void WaitsAtLeast16MinutesAfterTheSixthRejectionInARow() =>
        Rejection(5, RandomFractionOfTheShortestWait).Wait.ShouldBe(TimeSpan.FromMilliseconds(960_000));

    [Fact]
    public void WaitsUnder32MinutesAfterTheSixthRejectionInARow() =>
        Rejection(5, RandomFractionOfTheLongestWait).Wait.ShouldBe(TimeSpan.FromMilliseconds(1_919_999));

    [Fact]
    public void WaitsAtLeast30MinutesAfterTheSeventhRejectionInARow() =>
        Rejection(6, RandomFractionOfTheShortestWait).Wait.ShouldBe(TimeSpan.FromMilliseconds(1_800_000));

    [Fact]
    public void WaitsUnder60MinutesAfterTheSeventhRejectionInARow() =>
        Rejection(6, RandomFractionOfTheLongestWait).Wait.ShouldBe(TimeSpan.FromMilliseconds(3_599_999));

    [Fact]
    public void WaitsAtLeast30MinutesAfterTheTwentiethRejectionInARow() =>
        Rejection(19, RandomFractionOfTheShortestWait).Wait.ShouldBe(TimeSpan.FromMilliseconds(1_800_000));

    [Fact]
    public void WaitsUnder60MinutesAfterTheTwentiethRejectionInARow() =>
        Rejection(19, RandomFractionOfTheLongestWait).Wait.ShouldBe(TimeSpan.FromMilliseconds(3_599_999));

    [Fact]
    public void CountsTheRejectionInTheRun() =>
        Rejection(3, RandomFractionOfTheShortestWait).RejectionsInARow.ShouldBe(4);

    [Fact]
    public void ReportsTheFirstRejectionOfARunInFull() =>
        Rejection(0, RandomFractionOfTheShortestWait).Kind.ShouldBe(RetryKind.RejectionReportedInFull);

    [Fact]
    public void LogsALaterRejectionOfARunAsAWarning() =>
        Rejection(1, RandomFractionOfTheShortestWait).Kind.ShouldBe(RetryKind.RejectionLoggedAsAWarning);

    [Fact]
    public void ReportsALaterRejectionOfARequestTheApplicationAskedForInFull()
    {
        var retry = Retries.OfAFailedRequest(new FailedRequest(
            RequestRejected: true,
            RejectionsInARowBefore: 2,
            FailedAttemptsInARow: 1,
            ApplicationAskedForTheRequest: true,
            RandomFraction: RandomFractionOfTheShortestWait));

        retry.Kind.ShouldBe(RetryKind.RejectionReportedInFull);
        retry.RejectionsInARow.ShouldBe(3);
        retry.Wait.ShouldBe(TimeSpan.FromMilliseconds(120_000));
    }

    [Fact]
    public void WaitsAtLeast1SecondAfterTheFirstFailedAttempt() =>
        AnotherFailure(1, RandomFractionOfTheShortestWait).Wait.ShouldBe(TimeSpan.FromMilliseconds(1_000));

    [Fact]
    public void WaitsUnder2SecondsAfterTheFirstFailedAttempt() =>
        AnotherFailure(1, RandomFractionOfTheLongestWait).Wait.ShouldBe(TimeSpan.FromMilliseconds(1_999));

    [Fact]
    public void WaitsAtLeast4SecondsAfterTheThirdFailedAttemptInARow() =>
        AnotherFailure(3, RandomFractionOfTheShortestWait).Wait.ShouldBe(TimeSpan.FromMilliseconds(4_000));

    [Fact]
    public void WaitsUnder8SecondsAfterTheThirdFailedAttemptInARow() =>
        AnotherFailure(3, RandomFractionOfTheLongestWait).Wait.ShouldBe(TimeSpan.FromMilliseconds(7_999));

    [Fact]
    public void WaitsAtLeast256SecondsAfterTheNinthFailedAttemptInARow() =>
        AnotherFailure(9, RandomFractionOfTheShortestWait).Wait.ShouldBe(TimeSpan.FromMilliseconds(256_000));

    [Fact]
    public void WaitsUnder512SecondsAfterTheNinthFailedAttemptInARow() =>
        AnotherFailure(9, RandomFractionOfTheLongestWait).Wait.ShouldBe(TimeSpan.FromMilliseconds(511_999));

    [Fact]
    public void WaitsAtLeast256SecondsAfterTheThirtiethFailedAttemptInARow() =>
        AnotherFailure(30, RandomFractionOfTheShortestWait).Wait.ShouldBe(TimeSpan.FromMilliseconds(256_000));

    [Fact]
    public void WaitsUnder512SecondsAfterTheThirtiethFailedAttemptInARow() =>
        AnotherFailure(30, RandomFractionOfTheLongestWait).Wait.ShouldBe(TimeSpan.FromMilliseconds(511_999));

    [Fact]
    public void AnotherFailureIsNotARejection() =>
        AnotherFailure(1, RandomFractionOfTheShortestWait).Kind.ShouldBe(RetryKind.AnotherFailure);

    [Fact]
    public void AnotherFailureLeavesTheCountOfRejectionsInARowAsItWas()
    {
        var retry = Retries.OfAFailedRequest(new FailedRequest(
            RequestRejected: false,
            RejectionsInARowBefore: 3,
            FailedAttemptsInARow: 4,
            ApplicationAskedForTheRequest: false,
            RandomFraction: RandomFractionOfTheShortestWait));

        retry.RejectionsInARow.ShouldBe(3);
    }

    [Fact]
    public void TheSecondRejectedPollInARowWaitsOutTheRejectionWaitWhenItIsLongerThanThePollingInterval()
    {
        var retry = Retries.OfAFailedPoll(new FailedPoll(
            PollRejected: true,
            RejectionsInARowBefore: 1,
            ApplicationAskedForThePoll: false,
            RandomFraction: RandomFractionOfTheShortestWait,
            PollingInterval: TimeSpan.FromMilliseconds(30_000)));

        retry.Wait.ShouldBe(TimeSpan.FromMilliseconds(60_000));
    }

    [Fact]
    public void ARejectedPollWaitsOutThePollingIntervalWhenItIsLongerThanTheRejectionWait()
    {
        var retry = Retries.OfAFailedPoll(new FailedPoll(
            PollRejected: true,
            RejectionsInARowBefore: 0,
            ApplicationAskedForThePoll: false,
            RandomFraction: RandomFractionOfTheLongestWait,
            PollingInterval: TimeSpan.FromMilliseconds(300_000)));

        retry.Wait.ShouldBe(TimeSpan.FromMilliseconds(300_000));
    }

    [Fact]
    public void TheSeventhRejectedPollInARowWaitsUpTo60Minutes()
    {
        var retry = Retries.OfAFailedPoll(new FailedPoll(
            PollRejected: true,
            RejectionsInARowBefore: 6,
            ApplicationAskedForThePoll: false,
            RandomFraction: RandomFractionOfTheLongestWait,
            PollingInterval: TimeSpan.FromMilliseconds(300_000)));

        retry.Wait.ShouldBe(TimeSpan.FromMilliseconds(3_599_999));
    }

    [Fact]
    public void ARejectedPollAddsOneToTheRejectionsInARow()
    {
        var retry = Retries.OfAFailedPoll(new FailedPoll(
            PollRejected: true,
            RejectionsInARowBefore: 2,
            ApplicationAskedForThePoll: false,
            RandomFraction: RandomFractionOfTheShortestWait,
            PollingInterval: TimeSpan.FromMilliseconds(30_000)));

        retry.RejectionsInARow.ShouldBe(3);
    }

    [Fact]
    public void ReportsTheFirstRejectedPollOfARunInFull()
    {
        var retry = Retries.OfAFailedPoll(new FailedPoll(
            PollRejected: true,
            RejectionsInARowBefore: 0,
            ApplicationAskedForThePoll: false,
            RandomFraction: RandomFractionOfTheShortestWait,
            PollingInterval: TimeSpan.FromMilliseconds(30_000)));

        retry.Kind.ShouldBe(RetryKind.RejectionReportedInFull);
    }

    [Fact]
    public void LogsALaterRejectedPollOfARunAsAWarning()
    {
        var retry = Retries.OfAFailedPoll(new FailedPoll(
            PollRejected: true,
            RejectionsInARowBefore: 1,
            ApplicationAskedForThePoll: false,
            RandomFraction: RandomFractionOfTheShortestWait,
            PollingInterval: TimeSpan.FromMilliseconds(30_000)));

        retry.Kind.ShouldBe(RetryKind.RejectionLoggedAsAWarning);
    }

    [Fact]
    public void ReportsALaterRejectedPollTheApplicationAskedForInFull()
    {
        var retry = Retries.OfAFailedPoll(new FailedPoll(
            PollRejected: true,
            RejectionsInARowBefore: 1,
            ApplicationAskedForThePoll: true,
            RandomFraction: RandomFractionOfTheShortestWait,
            PollingInterval: TimeSpan.FromMilliseconds(30_000)));

        retry.Kind.ShouldBe(RetryKind.RejectionReportedInFull);
    }

    [Fact]
    public void APollThatFailedWithoutBeingRejectedIsAnotherFailure()
    {
        var retry = Retries.OfAFailedPoll(new FailedPoll(
            PollRejected: false,
            RejectionsInARowBefore: 0,
            ApplicationAskedForThePoll: false,
            RandomFraction: RandomFractionOfTheShortestWait,
            PollingInterval: TimeSpan.FromMilliseconds(30_000)));

        retry.Kind.ShouldBe(RetryKind.AnotherFailure);
    }

    [Fact]
    public void APollThatFailedWithoutBeingRejectedLeavesTheRejectionsInARowAsTheyWere()
    {
        var retry = Retries.OfAFailedPoll(new FailedPoll(
            PollRejected: false,
            RejectionsInARowBefore: 3,
            ApplicationAskedForThePoll: false,
            RandomFraction: RandomFractionOfTheShortestWait,
            PollingInterval: TimeSpan.FromMilliseconds(30_000)));

        retry.RejectionsInARow.ShouldBe(3);
    }

    [Fact]
    public void APollThatFailedWithoutBeingRejectedWaitsItsPollingInterval()
    {
        var retry = Retries.OfAFailedPoll(new FailedPoll(
            PollRejected: false,
            RejectionsInARowBefore: 3,
            ApplicationAskedForThePoll: false,
            RandomFraction: RandomFractionOfTheLongestWait,
            PollingInterval: TimeSpan.FromMilliseconds(30_000)));

        retry.Wait.ShouldBe(TimeSpan.FromMilliseconds(30_000));
    }

    [Fact]
    public void PausesTelemetryAtLeast30SecondsAfterTheFirstRejectedReport()
    {
        var pause = Retries.TelemetryPauseAfterARejectedReport(
            new RejectedTelemetryReport(RejectedReportsInARowBefore: 0, RandomFraction: RandomFractionOfTheShortestWait));

        pause.Pause.ShouldBe(TimeSpan.FromMilliseconds(30_000));
    }

    [Fact]
    public void PausesTelemetryUnder1MinuteAfterTheFirstRejectedReport()
    {
        var pause = Retries.TelemetryPauseAfterARejectedReport(
            new RejectedTelemetryReport(RejectedReportsInARowBefore: 0, RandomFraction: RandomFractionOfTheLongestWait));

        pause.Pause.ShouldBe(TimeSpan.FromMilliseconds(59_999));
    }

    [Fact]
    public void PausesTelemetryAtLeast2MinutesAfterTheThirdRejectedReportInARow()
    {
        var pause = Retries.TelemetryPauseAfterARejectedReport(
            new RejectedTelemetryReport(RejectedReportsInARowBefore: 2, RandomFraction: RandomFractionOfTheShortestWait));

        pause.Pause.ShouldBe(TimeSpan.FromMilliseconds(120_000));
    }

    [Fact]
    public void PausesTelemetryUnder60MinutesAfterTheTwentiethRejectedReportInARow()
    {
        var pause = Retries.TelemetryPauseAfterARejectedReport(
            new RejectedTelemetryReport(RejectedReportsInARowBefore: 19, RandomFraction: RandomFractionOfTheLongestWait));

        pause.Pause.ShouldBe(TimeSpan.FromMilliseconds(3_599_999));
    }

    [Fact]
    public void CountsTheRejectedReportInTheRun()
    {
        var pause = Retries.TelemetryPauseAfterARejectedReport(
            new RejectedTelemetryReport(RejectedReportsInARowBefore: 2, RandomFraction: RandomFractionOfTheShortestWait));

        pause.RejectedReportsInARow.ShouldBe(3);
    }

    [Fact]
    public void NamesAWaitUnderAMinuteInWholeSeconds() =>
        Retries.WaitInWords(TimeSpan.FromMilliseconds(43_200)).ShouldBe("43 seconds");

    [Fact]
    public void NamesAWaitOfOneSecondInTheSingular() =>
        Retries.WaitInWords(TimeSpan.FromMilliseconds(1_000)).ShouldBe("1 second");

    [Fact]
    public void NamesAWaitThatRoundsUpToSixtySecondsAsAMinute() =>
        Retries.WaitInWords(TimeSpan.FromMilliseconds(59_999)).ShouldBe("1 minute");

    [Fact]
    public void NamesAWaitOfAMinuteInTheSingular() =>
        Retries.WaitInWords(TimeSpan.FromMilliseconds(60_000)).ShouldBe("1 minute");

    [Fact]
    public void NamesALongerWaitInWholeMinutes() =>
        Retries.WaitInWords(TimeSpan.FromMilliseconds(2_700_000)).ShouldBe("45 minutes");

    private static Retry Rejection(int rejectionsInARowBefore, double randomFraction) =>
        Retries.OfAFailedRequest(new FailedRequest(
            RequestRejected: true,
            RejectionsInARowBefore: rejectionsInARowBefore,
            FailedAttemptsInARow: rejectionsInARowBefore + 1,
            ApplicationAskedForTheRequest: false,
            RandomFraction: randomFraction));

    private static Retry AnotherFailure(int failedAttemptsInARow, double randomFraction) =>
        Retries.OfAFailedRequest(new FailedRequest(
            RequestRejected: false,
            RejectionsInARowBefore: 0,
            FailedAttemptsInARow: failedAttemptsInARow,
            ApplicationAskedForTheRequest: false,
            RandomFraction: randomFraction));
}
