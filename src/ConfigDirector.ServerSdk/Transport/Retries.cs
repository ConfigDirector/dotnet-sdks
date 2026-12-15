using System.Globalization;

namespace ConfigDirector.Transport;

internal enum RetryKind
{
    RejectionReportedInFull,
    RejectionLoggedAsAWarning,
    AnotherFailure,
}

internal readonly record struct Retry(RetryKind Kind, int RejectionsInARow, TimeSpan Wait);

internal readonly record struct FailedRequest(
    bool RequestRejected,
    int RejectionsInARowBefore,
    int FailedAttemptsInARow,
    bool ApplicationAskedForTheRequest,
    double RandomFraction);

internal readonly record struct FailedPoll(
    bool PollRejected,
    int RejectionsInARowBefore,
    bool ApplicationAskedForThePoll,
    double RandomFraction,
    TimeSpan PollingInterval);

internal readonly record struct RejectedTelemetryReport(int RejectedReportsInARowBefore, double RandomFraction);

internal readonly record struct TelemetryPause(int RejectedReportsInARow, TimeSpan Pause);

internal static class Retries
{
    private const long MillisecondsPerSecond = 1_000;
    private const long MillisecondsPerMinute = 60_000;
    private const long SecondsPerMinute = 60;
    private const int LongestRejectionStepMinutes = 60;
    private const int LargestReconnectStepExponent = 9;

    private static readonly int[] DoublingRejectionStepsMinutes = [1, 2, 4, 8, 16, 32];

    internal static bool IsRejectionStatus(int? status) => status is >= 400 and < 500 and not 429;

    internal static Retry OfAFailedRequest(FailedRequest failedRequest)
    {
        if (!failedRequest.RequestRejected)
        {
            return new Retry(
                RetryKind.AnotherFailure,
                failedRequest.RejectionsInARowBefore,
                WaitSpreadOverStep(
                    ReconnectStepMilliseconds(failedRequest.FailedAttemptsInARow), failedRequest.RandomFraction));
        }

        return OfARejectedRequest(
            failedRequest.RejectionsInARowBefore,
            failedRequest.ApplicationAskedForTheRequest,
            failedRequest.RandomFraction);
    }

    internal static Retry OfAFailedPoll(FailedPoll failedPoll)
    {
        if (!failedPoll.PollRejected)
        {
            return new Retry(RetryKind.AnotherFailure, failedPoll.RejectionsInARowBefore, failedPoll.PollingInterval);
        }

        var retry = OfARejectedRequest(
            failedPoll.RejectionsInARowBefore, failedPoll.ApplicationAskedForThePoll, failedPoll.RandomFraction);
        return retry with { Wait = retry.Wait > failedPoll.PollingInterval ? retry.Wait : failedPoll.PollingInterval };
    }

    internal static TelemetryPause TelemetryPauseAfterARejectedReport(RejectedTelemetryReport rejectedReport)
    {
        var rejectedReportsInARow = rejectedReport.RejectedReportsInARowBefore + 1;
        return new TelemetryPause(
            rejectedReportsInARow,
            WaitSpreadOverStep(RejectionStepMilliseconds(rejectedReportsInARow), rejectedReport.RandomFraction));
    }

    internal static string WaitInWords(TimeSpan wait)
    {
        var wholeSeconds = WholeCountOf(wait, MillisecondsPerSecond);
        if (wholeSeconds < SecondsPerMinute)
        {
            return CountInWords(wholeSeconds, "second");
        }

        return CountInWords(WholeCountOf(wait, MillisecondsPerMinute), "minute");
    }

    private static Retry OfARejectedRequest(
        int rejectionsInARowBefore, bool applicationAskedForTheRequest, double randomFraction)
    {
        var rejectionsInARow = rejectionsInARowBefore + 1;
        var firstRejectionOfTheRun = rejectionsInARowBefore == 0;
        var reportedInFull = firstRejectionOfTheRun || applicationAskedForTheRequest;
        return new Retry(
            reportedInFull ? RetryKind.RejectionReportedInFull : RetryKind.RejectionLoggedAsAWarning,
            rejectionsInARow,
            WaitSpreadOverStep(RejectionStepMilliseconds(rejectionsInARow), randomFraction));
    }

    private static long RejectionStepMilliseconds(int rejectionsInARow)
    {
        var stepMinutes = rejectionsInARow <= DoublingRejectionStepsMinutes.Length
            ? DoublingRejectionStepsMinutes[rejectionsInARow - 1]
            : LongestRejectionStepMinutes;
        return stepMinutes * MillisecondsPerMinute;
    }

    private static long ReconnectStepMilliseconds(int failedAttemptsInARow)
    {
        var exponent = Math.Min(failedAttemptsInARow, LargestReconnectStepExponent);
        return (1L << exponent) * MillisecondsPerSecond;
    }

    private static TimeSpan WaitSpreadOverStep(long stepMilliseconds, double randomFraction)
    {
        var fixedHalfMilliseconds = stepMilliseconds / 2;
        var randomHalfMilliseconds = (long)Math.Floor(randomFraction * fixedHalfMilliseconds);
        return TimeSpan.FromTicks((fixedHalfMilliseconds + randomHalfMilliseconds) * TimeSpan.TicksPerMillisecond);
    }

    private static long WholeCountOf(TimeSpan wait, long millisecondsPerUnit) =>
        (long)Math.Round(wait.TotalMilliseconds / millisecondsPerUnit, MidpointRounding.AwayFromZero);

    private static string CountInWords(long count, string unit)
    {
        var number = count.ToString(CultureInfo.InvariantCulture);
        return count == 1 ? $"{number} {unit}" : $"{number} {unit}s";
    }
}
