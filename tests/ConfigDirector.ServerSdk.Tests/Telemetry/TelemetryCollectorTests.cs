using System.Net;
using System.Text.Json;
using ConfigDirector.Telemetry;
using ConfigDirector.Tests.Integration;

namespace ConfigDirector.Tests.Telemetry;

public sealed class TelemetryCollectorTests : IDisposable
{
    private readonly SdkServer _server = new();
    private readonly CapturingLoggerFactory _loggerFactory = new();

    [Fact]
    public async Task ReportsWhatWasEvaluatedOnTheInterval()
    {
        await using var collector = Collector(flushInterval: TimeSpan.FromMilliseconds(50));

        Record(collector);

        await WaitForReportAsync();
        Evaluations()[0].GetProperty("event").GetProperty("key").GetString().ShouldBe("my-config");
    }

    [Fact]
    public async Task CollapsesRepeatedEvaluationsIntoACount()
    {
        await using var collector = Collector();
        for (var index = 0; index < 4; index++)
        {
            Record(collector);
        }

        await collector.FlushAsync(TestContext.Current.CancellationToken);

        Evaluations().Length.ShouldBe(1);
        Evaluations()[0].GetProperty("count").GetInt32().ShouldBe(4);
    }

    [Fact]
    public async Task CapturesTheContextAConfigWasEvaluatedAgainst()
    {
        await using var collector = Collector();

        Record(collector, context: new Context { Id = "user-1", Name = "Ada" });
        await collector.FlushAsync(TestContext.Current.CancellationToken);

        var captured = Payload().GetProperty("discreteEvents").GetProperty("capturedContexts");
        captured.GetArrayLength().ShouldBe(1);
        captured[0].GetProperty("id").GetString().ShouldBe("user-1");
        Evaluations()[0].GetProperty("event").GetProperty("contextId").GetString().ShouldBe("user-1");
    }

    [Fact]
    public async Task SendsATrackedEventRecordedAfterAFullBatchWasSentOnTheFollowingBatch()
    {
        await using var collector = Collector();
        for (var index = 0; index < 1_000; index++)
        {
            Track(collector);
        }

        await collector.FlushAsync(TestContext.Current.CancellationToken);
        Track(collector, "after-the-full-batch");
        await collector.FlushAsync(TestContext.Current.CancellationToken);

        TrackedEvents(_server.Bodies[0]).Length.ShouldBe(1_000);
        TrackedEvents(_server.Bodies[1]).ShouldHaveSingleItem().GetProperty("name").GetString().ShouldBe("after-the-full-batch");
    }

    [Fact]
    public async Task LogsARepeatedTrackedEventCauseOnceUntilTheBatchIsSentAndAgainInTheFollowingBatch()
    {
        await using var collector = Collector();

        Track(collector, string.Empty);
        Track(collector, string.Empty);
        await collector.FlushAsync(TestContext.Current.CancellationToken);
        var warningsInTheFirstBatch = TrackedEventWarnings();
        Track(collector, string.Empty);
        Track(collector, string.Empty);
        await collector.FlushAsync(TestContext.Current.CancellationToken);

        warningsInTheFirstBatch.ShouldBe(1);
        TrackedEventWarnings().ShouldBe(2);
    }

    [Fact]
    public async Task KeepsReportingTrackedEventsAfterAReportTooLargeForConfigDirector()
    {
        _server.Replies(HttpStatusCode.RequestEntityTooLarge);
        await using var collector = Collector();

        Track(collector, "in-the-refused-report");
        await collector.FlushAsync(TestContext.Current.CancellationToken);
        Track(collector, "in-the-next-report");
        await collector.FlushAsync(TestContext.Current.CancellationToken);

        TrackedEvents(_server.Bodies[1]).ShouldHaveSingleItem().GetProperty("name").GetString().ShouldBe("in-the-next-report");
    }

    [Fact]
    public async Task ReportsATrackedEventWithoutWaitingForAnEvaluation()
    {
        await using var collector = Collector();

        Track(collector);
        await collector.FlushAsync(TestContext.Current.CancellationToken);

        TrackedEvents(_server.Bodies[0]).ShouldHaveSingleItem();
        Evaluations().ShouldBeEmpty();
    }

    [Fact]
    public async Task LogsNoWarningForATrackedEventRecordedAfterTheServerRefusedTheSdkKey()
    {
        _server.Replies(HttpStatusCode.Forbidden);
        await using var collector = Collector();
        Track(collector);
        await collector.FlushAsync(TestContext.Current.CancellationToken);

        Track(collector, string.Empty);
        await collector.FlushAsync(TestContext.Current.CancellationToken);

        TrackedEventWarnings().ShouldBe(0);
        _server.Requests.ShouldBe(1);
    }

    [Fact]
    public async Task LetsAReportAlreadyBeingSentFinishWhenItIsClosed()
    {
        _server.ReplyDelay = TimeSpan.FromMilliseconds(300);
        var collector = Collector(flushInterval: TimeSpan.FromMilliseconds(20));
        Track(collector);
        await WaitForReportAsync();

        await collector.DisposeAsync();

        _loggerFactory.Logger.Entries.ShouldContain(entry => entry.EventId.Name == "Sent");
    }

    [Fact]
    public async Task IgnoresATrackedEventRecordedAfterItIsClosed()
    {
        var collector = Collector();
        await collector.DisposeAsync();

        Track(collector);
        await collector.FlushAsync(TestContext.Current.CancellationToken);

        _server.Requests.ShouldBe(0);
    }

    // An anonymous context still targets rules, but it is not persisted and must not be
    // identifiable in what is reported.
    [Fact]
    public async Task NeverIdentifiesAnAnonymousContext()
    {
        await using var collector = Collector();

        Record(collector, context: new Context { Id = "user-1", Anonymous = true });
        await collector.FlushAsync(TestContext.Current.CancellationToken);

        Payload().GetProperty("discreteEvents").GetProperty("capturedContexts").GetArrayLength().ShouldBe(0);
        Evaluations()[0].GetProperty("event").TryGetProperty("contextId", out _).ShouldBeFalse();
    }

    [Fact]
    public async Task CapturesNothingForAContextWithNoIdentifier()
    {
        await using var collector = Collector();

        Record(collector, context: new Context { Name = "Ada" });
        await collector.FlushAsync(TestContext.Current.CancellationToken);

        Payload().GetProperty("discreteEvents").GetProperty("capturedContexts").GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task CapturesNothingForAContextWhoseIdentifierIsBlank()
    {
        await using var collector = Collector();

        Record(collector, context: new Context { Id = string.Empty, Name = "Ada" });
        await collector.FlushAsync(TestContext.Current.CancellationToken);

        Payload().GetProperty("discreteEvents").GetProperty("capturedContexts").GetArrayLength().ShouldBe(0);
        Evaluations()[0].GetProperty("event").TryGetProperty("contextId", out _).ShouldBeFalse();
    }

    [Fact]
    public async Task CapturesAContextAtTheIdentifierNameAndTraitsLimitsWhole()
    {
        var context = new Context
        {
            Id = new string('i', 256),
            Name = new string('n', 256),
            Traits = { ["note"] = NoteOfTraitsJsonBytes(65_536) },
        };
        await using var collector = Collector();

        Record(collector, context: context);
        await collector.FlushAsync(TestContext.Current.CancellationToken);

        var captured = CapturedContexts().ShouldHaveSingleItem();
        captured.GetProperty("id").GetString().ShouldBe(context.Id);
        captured.GetProperty("name").GetString().ShouldBe(context.Name);
        captured.GetProperty("traits").GetRawText().Length.ShouldBe(65_536);
        InvalidContexts().ShouldBeEmpty();
    }

    [Fact]
    public async Task CapturesAContextWhoseIdentifierHas256CharactersOutsideTheBasicMultilingualPlane()
    {
        var identifier = string.Concat(Enumerable.Repeat(char.ConvertFromUtf32(0x1F600), 256));
        await using var collector = Collector();

        Record(collector, context: new Context { Id = identifier });
        await collector.FlushAsync(TestContext.Current.CancellationToken);

        CapturedContexts().ShouldHaveSingleItem().GetProperty("id").GetString().ShouldBe(identifier);
        InvalidContexts().ShouldBeEmpty();
    }

    [Fact]
    public async Task LeavesAContextWithAnIdentifierOf257CharactersOutRecordsIdentifierTooLongOncePerEvaluationAndKeepsTheEvaluations()
    {
        var identifier = new string('i', 257);
        await using var collector = Collector();

        Record(collector, context: new Context { Id = identifier });
        Record(collector, context: new Context { Id = identifier });
        await collector.FlushAsync(TestContext.Current.CancellationToken);

        CapturedContexts().ShouldBeEmpty();
        Payload().GetProperty("droppedEvents").GetProperty("capturedContexts").GetInt32().ShouldBe(0);
        var invalidContext = InvalidContexts().ShouldHaveSingleItem();
        invalidContext.GetProperty("count").GetInt32().ShouldBe(2);
        invalidContext.GetProperty("event").GetRawText().ShouldBe("""{"reason":"identifier-too-long"}""");
        var evaluation = Evaluations().ShouldHaveSingleItem();
        evaluation.GetProperty("count").GetInt32().ShouldBe(2);
        evaluation.GetProperty("event").GetProperty("contextId").GetString().ShouldBe(identifier);
        evaluation.GetProperty("event").GetProperty("contextKind").GetString().ShouldBe("user");
    }

    [Fact]
    public async Task LeavesAContextWithANameOf257CharactersOutAndRecordsNameTooLong()
    {
        await using var collector = Collector();

        Record(collector, context: new Context { Id = "42", Name = new string('n', 257) });
        await collector.FlushAsync(TestContext.Current.CancellationToken);

        CapturedContexts().ShouldBeEmpty();
        var invalidContext = InvalidContexts().ShouldHaveSingleItem();
        invalidContext.GetProperty("count").GetInt32().ShouldBe(1);
        invalidContext.GetProperty("event").GetRawText().ShouldBe("""{"reason":"name-too-long"}""");
        Evaluations()[0].GetProperty("event").GetProperty("contextId").GetString().ShouldBe("42");
    }

    [Fact]
    public async Task LeavesAContextWithTraitsOf65537BytesOfJsonOutAndRecordsTraitsTooLarge()
    {
        await using var collector = Collector();

        Record(collector, context: new Context { Id = "42", Traits = { ["note"] = NoteOfTraitsJsonBytes(65_537) } });
        await collector.FlushAsync(TestContext.Current.CancellationToken);

        CapturedContexts().ShouldBeEmpty();
        var invalidContext = InvalidContexts().ShouldHaveSingleItem();
        invalidContext.GetProperty("count").GetInt32().ShouldBe(1);
        invalidContext.GetProperty("event").GetRawText().ShouldBe("""{"reason":"traits-too-large"}""");
        Evaluations()[0].GetProperty("event").GetProperty("contextId").GetString().ShouldBe("42");
    }

    [Fact]
    public async Task CapturesAContextWhoseTraitsAre65536BytesOfJsonInEmojiAsTheSdkServerCountsThem()
    {
        var note = NoteOfTraitsJsonBytesRepeating(char.ConvertFromUtf32(0x1F600), textBytes: 4, bytes: 65_536);
        await using var collector = Collector();

        Record(collector, context: new Context { Id = "42", Traits = { ["note"] = note } });
        await collector.FlushAsync(TestContext.Current.CancellationToken);

        CapturedContexts().ShouldHaveSingleItem().GetProperty("id").GetString().ShouldBe("42");
        InvalidContexts().ShouldBeEmpty();
    }

    [Fact]
    public async Task LeavesAContextWhoseTraitsAre65537BytesOfJsonInEmojiOutAndRecordsTraitsTooLarge()
    {
        var note = NoteOfTraitsJsonBytesRepeating(char.ConvertFromUtf32(0x1F600), textBytes: 4, bytes: 65_537);
        await using var collector = Collector();

        Record(collector, context: new Context { Id = "42", Traits = { ["note"] = note } });
        await collector.FlushAsync(TestContext.Current.CancellationToken);

        CapturedContexts().ShouldBeEmpty();
        InvalidContexts().ShouldHaveSingleItem().GetProperty("event").GetRawText()
            .ShouldBe("""{"reason":"traits-too-large"}""");
    }

    [Fact]
    public async Task CapturesAContextWhoseTraitsAre65536BytesOfJsonInEscapedBasicMultilingualPlaneCharactersAsTheSdkServerCountsThem()
    {
        var note = NoteOfTraitsJsonBytesRepeating("\u007F\u0085\u00A0\u2028\uFEFF\uE000\u001F", textBytes: 20, bytes: 65_536);
        await using var collector = Collector();

        Record(collector, context: new Context { Id = "42", Traits = { ["note"] = note } });
        await collector.FlushAsync(TestContext.Current.CancellationToken);

        CapturedContexts().ShouldHaveSingleItem().GetProperty("id").GetString().ShouldBe("42");
        InvalidContexts().ShouldBeEmpty();
    }

    [Fact]
    public async Task LeavesAContextWhoseTraitsAre65537BytesOfJsonInEscapedBasicMultilingualPlaneCharactersOutAndRecordsTraitsTooLarge()
    {
        var note = NoteOfTraitsJsonBytesRepeating("\u007F\u0085\u00A0\u2028\uFEFF\uE000\u001F", textBytes: 20, bytes: 65_537);
        await using var collector = Collector();

        Record(collector, context: new Context { Id = "42", Traits = { ["note"] = note } });
        await collector.FlushAsync(TestContext.Current.CancellationToken);

        CapturedContexts().ShouldBeEmpty();
        InvalidContexts().ShouldHaveSingleItem().GetProperty("event").GetRawText()
            .ShouldBe("""{"reason":"traits-too-large"}""");
    }

    [Fact]
    public async Task LeavesAContextWhoseTraitsAre65537BytesOfJsonInBackslashesBeforeTextLikeAUnicodeEscapeOutAndRecordsTraitsTooLarge()
    {
        var note = NoteOfTraitsJsonBytesRepeating(@"\u00A0", textBytes: 7, bytes: 65_537);
        await using var collector = Collector();

        Record(collector, context: new Context { Id = "42", Traits = { ["note"] = note } });
        await collector.FlushAsync(TestContext.Current.CancellationToken);

        CapturedContexts().ShouldBeEmpty();
        InvalidContexts().ShouldHaveSingleItem().GetProperty("event").GetRawText()
            .ShouldBe("""{"reason":"traits-too-large"}""");
    }

    [Fact]
    public async Task RecordsIdentifierTooLongForAContextOverTheIdentifierAndTheTraitsLimits()
    {
        await using var collector = Collector();

        Record(
            collector,
            context: new Context { Id = new string('i', 257), Traits = { ["note"] = NoteOfTraitsJsonBytes(65_537) } });
        await collector.FlushAsync(TestContext.Current.CancellationToken);

        InvalidContexts().ShouldHaveSingleItem().GetProperty("event").GetRawText()
            .ShouldBe("""{"reason":"identifier-too-long"}""");
    }

    [Fact]
    public async Task ReportsAContextOverASizeLimitOnlyInTheReportOfTheFlushItWasRecordedIn()
    {
        await using var collector = Collector();

        Record(collector, context: new Context { Id = new string('i', 257) });
        await collector.FlushAsync(TestContext.Current.CancellationToken);
        Record(collector, context: new Context { Id = "42" });
        await collector.FlushAsync(TestContext.Current.CancellationToken);

        InvalidContexts(_server.Bodies[0]).ShouldHaveSingleItem();
        InvalidContexts(_server.Bodies[1]).ShouldBeEmpty();
    }

    [Fact]
    public async Task TreatsAContextWhoseTraitsAreNestedTooDeeplyToWriteAsJsonAsWithinTheSizeLimits()
    {
        var nested = TraitValue.FromArray([]);
        for (var depth = 0; depth < 1_000; depth++)
        {
            nested = TraitValue.FromArray([nested]);
        }

        await using var collector = Collector(eventQueueLimit: 100);

        Should.NotThrow(() => Record(collector, context: new Context { Id = "42", Traits = { ["nested"] = nested } }));
        for (var index = 0; index < 30; index++)
        {
            Record(collector, context: new Context { Id = $"user-{index}" });
        }

        await collector.FlushAsync(TestContext.Current.CancellationToken);

        Evaluations()[0].GetProperty("event").GetProperty("contextId").GetString().ShouldBe("42");
        Payload().GetProperty("droppedEvents").GetProperty("capturedContexts").GetInt32().ShouldBe(1);
        InvalidContexts().ShouldBeEmpty();
    }

    [Fact]
    public async Task CapturesAContextWhoseTraitsNest998ArraysDeepRecordedOnAThreadWithA256KilobyteStack()
    {
        var nested = TraitValue.FromArray([]);
        for (var depth = 1; depth < 998; depth++)
        {
            nested = TraitValue.FromArray([nested]);
        }

        await using var collector = Collector();

        var recordingThread = new Thread(
            () => Record(collector, context: new Context { Id = "42", Traits = { ["nested"] = nested } }),
            maxStackSize: 256 * 1024);
        recordingThread.Start();
        recordingThread.Join();
        await collector.FlushAsync(TestContext.Current.CancellationToken);

        var report = JsonDocument.Parse(_server.Bodies[0], new JsonDocumentOptions { MaxDepth = 1_003 }).RootElement;
        report.GetProperty("discreteEvents").GetProperty("capturedContexts").EnumerateArray()
            .ShouldHaveSingleItem().GetProperty("id").GetString().ShouldBe("42");
    }

    // Hashing an oversized value is the flush thread's work, so it has to happen on the way out
    // rather than being left for the server to receive in full.
    [Fact]
    public async Task ReportsAnOversizedValueByItsIdRatherThanInFull()
    {
        var oversized = new string('x', 600);
        await using var collector = Collector();

        collector.Record(
            "my-config", "default", oversized, false, EvaluationReason.FoundMatch, null, null, null, null, null, null);
        await collector.FlushAsync(TestContext.Current.CancellationToken);

        var evaluated = Evaluations()[0].GetProperty("event").GetProperty("evaluatedValue");
        evaluated.TryGetProperty("value", out _).ShouldBeFalse();
        evaluated.GetProperty("valueId").GetString()!.Length.ShouldBe(22);
    }

    [Fact]
    public async Task SendsNothingWhenNothingWasEvaluated()
    {
        await using var collector = Collector();

        await collector.FlushAsync(TestContext.Current.CancellationToken);

        _server.Requests.ShouldBe(0);
    }

    // Evaluations outnumber the contexts they were made against by a wide margin, so they get the
    // larger share of the limit.
    [Fact]
    public async Task GivesEvaluationsTheLargerShareOfTheQueueLimit()
    {
        await using var collector = Collector(eventQueueLimit: 10);

        for (var index = 0; index < 9; index++)
        {
            Record(collector, key: $"config-{index}");
        }

        await collector.FlushAsync(TestContext.Current.CancellationToken);

        // Seven of the nine fit; the rest were dropped and counted.
        Evaluations().Length.ShouldBe(7);
        Payload().GetProperty("droppedEvents").GetProperty("evaluatedConfig").GetInt32().ShouldBe(2);
    }

    [Fact]
    public async Task ReportsWhatIsLeftWhenItIsClosed()
    {
        var collector = Collector();
        Record(collector);

        await collector.DisposeAsync();

        _server.Requests.ShouldBe(1);
        Evaluations().Length.ShouldBe(1);
    }

    [Fact]
    public async Task ClosingTwiceReportsOnlyOnce()
    {
        var collector = Collector();
        Record(collector);

        await collector.DisposeAsync();
        await collector.DisposeAsync();

        _server.Requests.ShouldBe(1);
    }

    [Fact]
    public async Task IgnoresAnEvaluationRecordedAfterItIsClosed()
    {
        var collector = Collector();
        await collector.DisposeAsync();

        Record(collector);
        await collector.FlushAsync(TestContext.Current.CancellationToken);

        _server.Requests.ShouldBe(0);
    }

    // A report that cannot be sent must not take the flush loop down with it.
    [Fact]
    public async Task KeepsCollectingWhenTheServerCannotBeReached()
    {
        await using var collector = Collector(url: SdkServer.UnreachableUrl);
        Record(collector);

        await collector.FlushAsync(TestContext.Current.CancellationToken);
        Record(collector);

        await Should.NotThrowAsync(() => collector.FlushAsync(TestContext.Current.CancellationToken));
    }

    public void Dispose() => _server.Dispose();

    private TelemetryCollector Collector(
        TimeSpan? flushInterval = null, int eventQueueLimit = 5_000, Uri? url = null) =>
        new(new TelemetryCollectorOptions(
            "sdk-key", url ?? _server.BaseUrl, SdkIdentity.ServerSdk, _loggerFactory)
        {
            FlushInterval = flushInterval ?? TimeSpan.FromMinutes(5),
            EventQueueLimit = eventQueueLimit,
        });

    private static void Record(
        TelemetryCollector collector, string key = "my-config", Context? context = null) =>
        collector.Record(key, "default", "hello", false, EvaluationReason.FoundMatch, context, null, null, null, null, null);

    private static string NoteOfTraitsJsonBytes(int bytes) => new('a', bytes - """{"note":""}""".Length);

    private static string NoteOfTraitsJsonBytesRepeating(string text, int textBytes, int bytes)
    {
        var noteBytes = bytes - """{"note":""}""".Length;
        return string.Concat(Enumerable.Repeat(text, noteBytes / textBytes)) + new string('a', noteBytes % textBytes);
    }

    private static void Track(TelemetryCollector collector, string name = "checkout-completed") =>
        collector.RecordTrackedEvent(TrackedEventAdmission.Of(name, null, new TrackOptions(), DateTimeOffset.UtcNow));

    private static JsonElement[] TrackedEvents(string body) =>
        [.. JsonDocument.Parse(body).RootElement.GetProperty("discreteEvents").GetProperty("trackedEvents").EnumerateArray()];

    private int TrackedEventWarnings() =>
        _loggerFactory.Logger.Entries.Count(entry => entry.EventId.Name == "TrackedEventWarning");

    private async Task WaitForReportAsync()
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (_server.Requests == 0 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        _server.Requests.ShouldBeGreaterThan(0, "no telemetry report arrived");
    }

    private JsonElement Payload() => JsonDocument.Parse(_server.Bodies[0]).RootElement.Clone();

    private JsonElement[] Evaluations() =>
        [.. Payload().GetProperty("aggregatedEvents").GetProperty("evaluatedConfig").EnumerateArray()];

    private JsonElement[] CapturedContexts() =>
        [.. Payload().GetProperty("discreteEvents").GetProperty("capturedContexts").EnumerateArray()];

    private JsonElement[] InvalidContexts() => InvalidContexts(_server.Bodies[0]);

    private static JsonElement[] InvalidContexts(string body) =>
        [.. JsonDocument.Parse(body).RootElement.GetProperty("aggregatedEvents").GetProperty("invalidContext").EnumerateArray()];
}
