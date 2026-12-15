using ConfigDirector.Transport;

namespace ConfigDirector.Telemetry;

internal abstract record TelemetryReportOutcome
{
    private const int ReportTooLargeStatus = 413;

    internal static TelemetryReportOutcome OfAnAnsweredReport(int status)
    {
        if (Retries.IsRejectionStatus(status) && status != ReportTooLargeStatus)
        {
            return new Rejected(status);
        }

        return status is >= 200 and < 300 ? new Accepted() : new AnotherFailure();
    }

    internal sealed record Accepted : TelemetryReportOutcome;

    internal sealed record NothingToReport : TelemetryReportOutcome;

    internal sealed record Rejected(int Status) : TelemetryReportOutcome;

    internal sealed record AnotherFailure : TelemetryReportOutcome;
}
