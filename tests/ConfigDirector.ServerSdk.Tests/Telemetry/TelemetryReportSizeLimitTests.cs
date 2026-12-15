using System.Text;
using System.Text.Json;
using ConfigDirector.Telemetry;
using ConfigDirector.Tests.Integration;
using Microsoft.Extensions.Logging;

namespace ConfigDirector.Tests.Telemetry;

public sealed class TelemetryReportSizeLimitTests : IDisposable
{
    private static readonly DateTimeOffset Start = new(2026, 12, 11, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset End = new(2026, 12, 11, 10, 0, 30, TimeSpan.Zero);

    private static readonly string LargestValue = new('あ', 500);
    private static readonly string LargestTraitsNote = new('t', 65_536 - """{"note":""}""".Length);
    private static readonly string LargestDetailsNote = new('d', 1_024 - """{"note":""}""".Length);

    private static readonly InvalidContextEntry InvalidContextSubmission =
        new(Start, End, 3, new InvalidContextEvent { KindSample = "Tenant" });

    private static readonly TrackedEventEntry TrackedEvent = new("checkout-completed", default, null, null, Start);

    private readonly SdkServer _server = new();
    private readonly CapturingLoggerFactory _loggerFactory = new();
    private readonly ControlledClock _clock = new();

    [Fact]
    public async Task SendsAReportUnderTheLimitByteForByteAsBefore()
    {
        var evaluated = EvaluatedConfigEvent.Create(
            "my-config",
            "default",
            "hello",
            false,
            EvaluationReason.FoundMatch,
            "user-a",
            ConfigType.String,
            contextKind: "user");
        var trackedEventWithEverything = ((TrackedEventAdmission.Admitted)TrackedEventAdmission.Of(
            "checkout-completed",
            new Context { Id = "user-a" },
            new TrackOptions { Value = 49.9, Details = new Dictionary<string, TrackedEventDetailValue> { ["plan"] = "pro" } },
            Start)).Entry;
        var report = new EventReport(
            [new AggregatedEvent(Start, End, 2, evaluated), new AggregatedEvent(Start, End, 1, evaluated)],
            7,
            [new Context { Id = "user-a", Name = "Zoë", Traits = { ["plan"] = "pro" } }, new Context { Id = "user-b" }],
            2,
            [InvalidContextSubmission],
            [trackedEventWithEverything, new TrackedEventEntry("checkout-started", default, null, null, End)]);
        await using var reporter = ReporterWithAppName("Zoë's shop");

        await reporter.ReportAsync(report, TestContext.Current.CancellationToken);

        _server.Bodies.ShouldHaveSingleItem().ShouldBe(
            $$$"""{"serverSdkKey":"sdk-key","metaContext":{"sdkName":"dotnet-server-sdk","sdkVersion":"{{{SdkIdentity.ServerSdk.Version}}}","appName":"Zoë's shop"},"discreteEvents":{"capturedContexts":[{"id":"user-a","kind":"user","name":"Zoë","traits":{"plan":"pro"}},{"id":"user-b","kind":"user"}],"trackedEvents":[{"name":"checkout-completed","contextKind":"user","contextIdentifier":"user-a","value":49.9,"details":{"plan":"pro"},"happenedAt":"2026-12-11T10:00:00.000Z"},{"name":"checkout-started","happenedAt":"2026-12-11T10:00:30.000Z"}]},"aggregatedEvents":{"evaluatedConfig":[{"startTime":"2026-12-11T10:00:00.000Z","endTime":"2026-12-11T10:00:30.000Z","count":2,"event":{"contextId":"user-a","contextKind":"user","key":"my-config","type":"string","defaultValue":{"value":"default"},"requestedType":"String","evaluatedValue":{"value":"hello"},"usedDefault":false,"evaluationReason":"found-match"}},{"startTime":"2026-12-11T10:00:00.000Z","endTime":"2026-12-11T10:00:30.000Z","count":1,"event":{"contextId":"user-a","contextKind":"user","key":"my-config","type":"string","defaultValue":{"value":"default"},"requestedType":"String","evaluatedValue":{"value":"hello"},"usedDefault":false,"evaluationReason":"found-match"}}],"invalidContext":[{"startTime":"2026-12-11T10:00:00.000Z","endTime":"2026-12-11T10:00:30.000Z","count":3,"event":{"reason":"invalid-context-kind","kindSample":"Tenant"}}]},"droppedEvents":{"evaluatedConfig":7,"capturedContexts":2}}""");
        Warnings().ShouldBeEmpty();
    }

    [Fact]
    public async Task SendsAReportOfExactly10485760BytesWholeWithoutAWarning()
    {
        var report = ReportOf(DistinctEvaluations(2_800), [ContextOf("user-a"), ContextOf("user-b")]);
        await using var reporter = await ReporterPaddingToAsync(10_485_760, report);

        await reporter.ReportAsync(report, TestContext.Current.CancellationToken);

        BodyBytes().ShouldBe(10_485_760);
        var payload = Payload();
        Evaluations(payload).Length.ShouldBe(2_800);
        CapturedContextIdentifiers(payload).ShouldBe(["user-a", "user-b"]);
        DroppedEvents(payload).ShouldBe("""{"evaluatedConfig":7,"capturedContexts":2}""");
        Warnings().ShouldBeEmpty();
    }

    [Fact]
    public async Task LeavesTheLastCapturedContextOutOfAReportOneByteOverTheLimitAndCountsIt()
    {
        var report = ReportOf(DistinctEvaluations(2_800), [ContextOf("user-a"), ContextOf("user-b")]);
        await using var reporter = await ReporterPaddingToAsync(10_485_761, report);

        await reporter.ReportAsync(report, TestContext.Current.CancellationToken);

        BodyBytes().ShouldBeLessThanOrEqualTo(10_485_760);
        var payload = Payload();
        Evaluations(payload).Length.ShouldBe(2_800);
        CapturedContextIdentifiers(payload).ShouldBe(["user-a"]);
        DroppedEvents(payload).ShouldBe("""{"evaluatedConfig":7,"capturedContexts":3}""");
        Warnings().ShouldBe([WarningOf(0, 1)]);
    }

    [Fact]
    public async Task FitsOneMoreEvaluationWhenItIsExactlyTheRoomLeftAndLeavesTheContextOut()
    {
        IReadOnlyList<AggregatedEvent> evaluations = [.. DistinctEvaluations(2_800), EvaluationOf("config-last")];
        await using var reporter = await ReporterPaddingToAsync(10_485_760, ReportOf(evaluations, []));

        await reporter.ReportAsync(ReportOf(evaluations, [ContextOf("user-a")]), TestContext.Current.CancellationToken);

        BodyBytes().ShouldBe(10_485_760);
        var payload = Payload();
        var sent = Evaluations(payload);
        sent.Length.ShouldBe(2_801);
        KeyOf(sent[^1]).ShouldBe("config-last");
        CapturedContextIdentifiers(payload).ShouldBeEmpty();
        DroppedEvents(payload).ShouldBe("""{"evaluatedConfig":7,"capturedContexts":3}""");
        Warnings().ShouldBe([WarningOf(0, 1)]);
    }

    [Fact]
    public async Task LeavesTheLastEvaluationOutWhenADigitMoreInTheDroppedContextsCountPassesTheLimit()
    {
        var evaluations = DistinctEvaluations(2_800);
        await using var reporter = await ReporterPaddingToAsync(
            10_485_760, ReportOf(evaluations, [], droppedContexts: 9));

        await reporter.ReportAsync(
            ReportOf(evaluations, [ContextOf("user-a")], droppedContexts: 9), TestContext.Current.CancellationToken);

        BodyBytes().ShouldBeLessThanOrEqualTo(10_485_760);
        var payload = Payload();
        var sent = Evaluations(payload);
        sent.Length.ShouldBe(2_799);
        KeyOf(sent[^1]).ShouldBe("config-2798");
        CapturedContextIdentifiers(payload).ShouldBeEmpty();
        DroppedEvents(payload).ShouldBe("""{"evaluatedConfig":8,"capturedContexts":10}""");
        Warnings().ShouldBe([WarningOf(1, 1)]);
    }

    [Fact]
    public async Task LeavesASecondEvaluationOutWhenADigitMoreInTheDroppedEvaluationsCountPassesTheLimit()
    {
        var evaluations = DistinctEvaluations(2_800);
        await using var reporter = await ReporterPaddingToAsync(
            10_485_761, ReportOf(evaluations, [], droppedEvaluations: 10));

        await reporter.ReportAsync(
            ReportOf([.. evaluations, EvaluationOf("config-last", count: 10)], [], droppedEvaluations: 0),
            TestContext.Current.CancellationToken);

        BodyBytes().ShouldBeLessThanOrEqualTo(10_485_760);
        var payload = Payload();
        var sent = Evaluations(payload);
        sent.Length.ShouldBe(2_799);
        KeyOf(sent[^1]).ShouldBe("config-2798");
        DroppedEvents(payload).ShouldBe("""{"evaluatedConfig":11,"capturedContexts":2}""");
        Warnings().ShouldBe([WarningOf(11, 0)]);
    }

    [Fact]
    public async Task LeavesTheFirstContextOutWhenADigitMoreInTheDroppedContextsCountPassesTheLimit()
    {
        var evaluations = DistinctEvaluations(2_800);
        await using var reporter = await ReporterPaddingToAsync(
            10_485_760, ReportOf(evaluations, [ContextOf("user-a")], droppedContexts: 9));

        await reporter.ReportAsync(
            ReportOf(evaluations, [ContextOf("user-a"), ContextOf("user-b")], droppedContexts: 9),
            TestContext.Current.CancellationToken);

        BodyBytes().ShouldBeLessThanOrEqualTo(10_485_760);
        var payload = Payload();
        Evaluations(payload).Length.ShouldBe(2_800);
        CapturedContextIdentifiers(payload).ShouldBeEmpty();
        DroppedEvents(payload).ShouldBe("""{"evaluatedConfig":7,"capturedContexts":11}""");
        Warnings().ShouldBe([WarningOf(0, 2)]);
    }

    [Fact]
    public async Task KeepsTheTrackedEventsTheInvalidContextSubmissionsAndTheFirstEvaluationsAndLeavesEveryCapturedContextOut()
    {
        IReadOnlyList<AggregatedEvent> evaluations =
            [.. Enumerable.Range(0, 3_800).Select(index => EvaluationOf($"config-{index:D4}", count: 1_000 + index))];
        var reportHoldingTheFirst2800 = ReportOf(
            [.. evaluations.Take(2_800)], [], droppedEvaluations: 4_299_507, droppedContexts: 4);
        await using var reporter = await ReporterPaddingToAsync(10_485_760, reportHoldingTheFirst2800);

        await reporter.ReportAsync(
            ReportOf(evaluations, [ContextOf("user-a"), ContextOf("user-b")]), TestContext.Current.CancellationToken);

        BodyBytes().ShouldBe(10_485_760);
        var payload = Payload();
        var sent = Evaluations(payload);
        sent.Select(KeyOf).ShouldBe(Enumerable.Range(0, 2_800).Select(index => $"config-{index:D4}"));
        sent.Select(entry => entry.GetProperty("count").GetInt32()).ShouldBe(Enumerable.Range(1_000, 2_800));
        payload.GetProperty("discreteEvents").GetProperty("trackedEvents").GetRawText()
            .ShouldBe("""[{"name":"checkout-completed","happenedAt":"2026-12-11T10:00:00.000Z"}]""");
        CapturedContextIdentifiers(payload).ShouldBeEmpty();
        payload.GetProperty("aggregatedEvents").GetProperty("invalidContext").GetRawText().ShouldBe(
            """[{"startTime":"2026-12-11T10:00:00.000Z","endTime":"2026-12-11T10:00:30.000Z","count":3,"event":{"reason":"invalid-context-kind","kindSample":"Tenant"}}]""");
        DroppedEvents(payload).ShouldBe("""{"evaluatedConfig":4299507,"capturedContexts":4}""");
        payload.GetProperty("serverSdkKey").GetString().ShouldBe("sdk-key");
        Warnings().ShouldBe([WarningOf(4_299_500, 2)]);
    }

    [Fact]
    public async Task SendsAtMost10485760BytesWithQueuesFullOfTheLargestEntriesAtEventQueueLimit100000()
    {
        await using var collector = CollectorAtTheLargestEventQueueLimit();
        for (var index = 0; index < 1_000; index++)
        {
            collector.RecordTrackedEvent(TrackedEventAdmission.Of(
                $"checkout-{index}",
                null,
                new TrackOptions
                {
                    Details = new Dictionary<string, TrackedEventDetailValue> { ["note"] = LargestDetailsNote },
                },
                Start));
        }

        for (var index = 0; index < 30_000; index++)
        {
            RecordTheLargestEvaluation(collector, $"config-{index}", LargestContextOf(index));
        }

        for (var index = 30_000; index < 70_000; index++)
        {
            RecordTheLargestEvaluation(collector, $"config-{index}");
        }

        await collector.FlushAsync(TestContext.Current.CancellationToken);

        var bodyBytes = BodyBytes();
        bodyBytes.ShouldBeLessThanOrEqualTo(10_485_760);
        bodyBytes.ShouldBeGreaterThan(10_000_000);
        var payload = Payload();
        var trackedEvents = payload.GetProperty("discreteEvents").GetProperty("trackedEvents");
        trackedEvents.GetArrayLength().ShouldBe(1_000);
        trackedEvents[999].GetProperty("details").GetProperty("note").GetString().ShouldBe(LargestDetailsNote);
        CapturedContextIdentifiers(payload).ShouldBeEmpty();
        var sent = Evaluations(payload);
        sent.Length.ShouldBeGreaterThan(0);
        sent.Select(KeyOf).ShouldBe(Enumerable.Range(0, sent.Length).Select(index => $"config-{index}"));
        sent[0].GetProperty("event").GetProperty("evaluatedValue").GetProperty("value").GetString()
            .ShouldBe(LargestValue);
        var evaluationsDropped = DroppedEvaluations(payload);
        (sent.Sum(entry => entry.GetProperty("count").GetInt32()) + evaluationsDropped).ShouldBe(70_000);
        DroppedCapturedContexts(payload).ShouldBe(30_000);
        Warnings().ShouldBe([WarningOf(evaluationsDropped, 30_000)]);
    }

    [Fact]
    public async Task LeavesAnAggregatedEntryOutWholeAndCountsTheEvaluationsItStoodFor()
    {
        await using var collector = CollectorAtTheLargestEventQueueLimit();
        for (var index = 0; index < 3_500; index++)
        {
            RecordTheLargestEvaluation(collector, $"config-{index}");
        }

        for (var index = 0; index < 5; index++)
        {
            RecordTheLargestEvaluation(collector, "config-1");
        }

        RecordTheLargestEvaluation(collector, "config-last");
        RecordTheLargestEvaluation(collector, "config-last");
        RecordTheLargestEvaluation(collector, "config-a", new Context { Id = "user-a" });

        await collector.FlushAsync(TestContext.Current.CancellationToken);

        BodyBytes().ShouldBeLessThanOrEqualTo(10_485_760);
        var payload = Payload();
        var sent = Evaluations(payload);
        var keys = sent.Select(KeyOf).ToList();
        keys.ShouldNotContain("config-last");
        keys.ShouldNotContain("config-a");
        (KeyOf(sent[1]), sent[1].GetProperty("count").GetInt32()).ShouldBe(("config-1", 6));
        var evaluationsDropped = DroppedEvaluations(payload);
        (sent.Sum(entry => entry.GetProperty("count").GetInt32()) + evaluationsDropped).ShouldBe(3_508);
        DroppedCapturedContexts(payload).ShouldBe(1);
        Warnings().ShouldBe([WarningOf(evaluationsDropped, 1)]);
    }

    public void Dispose() => _server.Dispose();

    private static AggregatedEvent EvaluationOf(string key, int count = 1) =>
        new(
            Start,
            End,
            count,
            EvaluatedConfigEvent.Create(
                key,
                new string('あ', 500),
                new string('い', 500),
                false,
                EvaluationReason.FoundMatch,
                configType: ConfigType.String));

    private static List<AggregatedEvent> DistinctEvaluations(int count) =>
        [.. Enumerable.Range(0, count).Select(index => EvaluationOf($"config-{index:D4}"))];

    private static Context ContextOf(string identifier) => new() { Id = identifier, Traits = { ["plan"] = "pro" } };

    private static Context LargestContextOf(int index) =>
        new()
        {
            Id = index.ToString("D256", System.Globalization.CultureInfo.InvariantCulture),
            Name = new string('n', 256),
            Traits = { ["note"] = LargestTraitsNote },
        };

    private static EventReport ReportOf(
        IReadOnlyList<AggregatedEvent> evaluations,
        IReadOnlyList<Context> contexts,
        int droppedEvaluations = 7,
        int droppedContexts = 2) =>
        new(evaluations, droppedEvaluations, contexts, droppedContexts, [InvalidContextSubmission], [TrackedEvent]);

    private static void RecordTheLargestEvaluation(TelemetryCollector collector, string key, Context? context = null) =>
        collector.Record(
            key, LargestValue, LargestValue, false, EvaluationReason.FoundMatch, context, ConfigType.String, null, null, null, null);

    private static string WarningOf(int evaluationsLeftOut, int capturedContextsLeftOut) =>
        $"The telemetry report reached the telemetry report size limit of 10485760 bytes. {evaluationsLeftOut} evaluations and {capturedContextsLeftOut} captured contexts were not reported.";

    private static string? KeyOf(JsonElement evaluation) => evaluation.GetProperty("event").GetProperty("key").GetString();

    private static JsonElement[] Evaluations(JsonElement payload) =>
        [.. payload.GetProperty("aggregatedEvents").GetProperty("evaluatedConfig").EnumerateArray()];

    private static string?[] CapturedContextIdentifiers(JsonElement payload) =>
        [.. payload.GetProperty("discreteEvents").GetProperty("capturedContexts").EnumerateArray()
            .Select(context => context.GetProperty("id").GetString())];

    private static string DroppedEvents(JsonElement payload) => payload.GetProperty("droppedEvents").GetRawText();

    private static int DroppedEvaluations(JsonElement payload) =>
        payload.GetProperty("droppedEvents").GetProperty("evaluatedConfig").GetInt32();

    private static int DroppedCapturedContexts(JsonElement payload) =>
        payload.GetProperty("droppedEvents").GetProperty("capturedContexts").GetInt32();

    private static async Task<int> BodyBytesWithoutAnAppNameAsync(EventReport report)
    {
        using var measuringServer = new SdkServer();
        using var measuringLoggerFactory = new CapturingLoggerFactory();
        await using var reporter = new HttpEventReporter(
            "sdk-key",
            measuringServer.BaseUrl,
            SdkIdentity.ServerSdk,
            new Metadata { AppName = string.Empty },
            measuringLoggerFactory);

        await reporter.ReportAsync(report, TestContext.Current.CancellationToken);

        return Encoding.UTF8.GetByteCount(measuringServer.Bodies.ShouldHaveSingleItem());
    }

    private async Task<HttpEventReporter> ReporterPaddingToAsync(int bodyBytes, EventReport report)
    {
        var padding = bodyBytes - await BodyBytesWithoutAnAppNameAsync(report);
        return ReporterWithAppName(new string('a', padding));
    }

    private HttpEventReporter ReporterWithAppName(string appName) =>
        new("sdk-key", _server.BaseUrl, SdkIdentity.ServerSdk, new Metadata { AppName = appName }, _loggerFactory);

    private TelemetryCollector CollectorAtTheLargestEventQueueLimit() =>
        new(new TelemetryCollectorOptions("sdk-key", _server.BaseUrl, SdkIdentity.ServerSdk, _loggerFactory)
        {
            FlushInterval = TimeSpan.FromMinutes(5),
            EventQueueLimit = TelemetryOptions.MaxEventQueueLimit,
            Wait = _clock.Wait,
        });

    private int BodyBytes() => Encoding.UTF8.GetByteCount(_server.Bodies.ShouldHaveSingleItem());

    private JsonElement Payload() => JsonDocument.Parse(_server.Bodies.ShouldHaveSingleItem()).RootElement.Clone();

    private string[] Warnings() =>
        [.. _loggerFactory.Logger.Entries.Where(entry => entry.Level == LogLevel.Warning).Select(entry => entry.Message)];
}
