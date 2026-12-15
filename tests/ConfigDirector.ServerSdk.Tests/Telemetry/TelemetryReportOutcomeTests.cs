using ConfigDirector.Telemetry;

namespace ConfigDirector.Tests.Telemetry;

public class TelemetryReportOutcomeTests
{
    [Fact]
    public void AReportAnswered400IsRejectedNamingTheStatus() =>
        TelemetryReportOutcome.OfAnAnsweredReport(400).ShouldBe(new TelemetryReportOutcome.Rejected(400));

    [Fact]
    public void AReportAnswered401IsRejectedNamingTheStatus() =>
        TelemetryReportOutcome.OfAnAnsweredReport(401).ShouldBe(new TelemetryReportOutcome.Rejected(401));

    [Fact]
    public void AReportAnswered404IsRejectedNamingTheStatus() =>
        TelemetryReportOutcome.OfAnAnsweredReport(404).ShouldBe(new TelemetryReportOutcome.Rejected(404));

    [Fact]
    public void AReportAnswered413FailedAnotherWay() =>
        TelemetryReportOutcome.OfAnAnsweredReport(413).ShouldBe(new TelemetryReportOutcome.AnotherFailure());

    [Fact]
    public void AReportAnswered429FailedAnotherWay() =>
        TelemetryReportOutcome.OfAnAnsweredReport(429).ShouldBe(new TelemetryReportOutcome.AnotherFailure());

    [Fact]
    public void AReportAnswered500FailedAnotherWay() =>
        TelemetryReportOutcome.OfAnAnsweredReport(500).ShouldBe(new TelemetryReportOutcome.AnotherFailure());

    [Fact]
    public void AReportAnswered200IsAccepted() =>
        TelemetryReportOutcome.OfAnAnsweredReport(200).ShouldBe(new TelemetryReportOutcome.Accepted());

    [Fact]
    public void AReportAnswered204IsAccepted() =>
        TelemetryReportOutcome.OfAnAnsweredReport(204).ShouldBe(new TelemetryReportOutcome.Accepted());
}
