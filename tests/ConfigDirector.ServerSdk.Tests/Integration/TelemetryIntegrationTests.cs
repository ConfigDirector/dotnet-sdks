using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace ConfigDirector.Tests.Integration;

// What an application's evaluations tell ConfigDirector, driven through the public API against a
// stubbed server. Every layer inside the SDK runs for real.
public sealed class TelemetryIntegrationTests : IDisposable
{
    private readonly SdkServer _server = new();

    [Fact]
    public async Task ReportsWhatAnApplicationEvaluated()
    {
        await using var client = Client();
        await client.InitializeAsync(TestContext.Current.CancellationToken);

        client.GetValue("integer-config", 0);
        await FlushAsync(client);

        var evaluated = Evaluations()[0].GetProperty("event");
        evaluated.GetProperty("key").GetString().ShouldBe("integer-config");
        evaluated.GetProperty("evaluatedValue").GetProperty("value").GetString().ShouldBe("25");
        evaluated.GetProperty("defaultValue").GetProperty("value").GetString().ShouldBe("0");
        evaluated.GetProperty("requestedType").GetString().ShouldBe("Int32");
        evaluated.GetProperty("usedDefault").GetBoolean().ShouldBeFalse();
        evaluated.GetProperty("evaluationReason").GetString().ShouldBe("found-match");
    }

    [Fact]
    public async Task ReportsTheTypeTheConfigWasDeclaredWithAndTheServersValueId()
    {
        await using var client = Client();
        await client.InitializeAsync(TestContext.Current.CancellationToken);

        client.GetValue("integer-config", 0);
        await FlushAsync(client);

        var evaluated = Evaluations()[0].GetProperty("event");
        evaluated.GetProperty("type").GetString().ShouldBe("integer");
        evaluated.GetProperty("evaluatedValueId").GetString().ShouldNotBeNullOrEmpty();
    }

    [Fact]
    public async Task ReportsThatADefaultWasUsedForAKeyTheServerDoesNotKnow()
    {
        await using var client = Client();
        await client.InitializeAsync(TestContext.Current.CancellationToken);

        client.GetValue("no-such-config", "fallback");
        await FlushAsync(client);

        var evaluated = Evaluations()[0].GetProperty("event");
        evaluated.GetProperty("usedDefault").GetBoolean().ShouldBeTrue();
        evaluated.GetProperty("evaluationReason").GetString().ShouldBe("config-state-missing");
        evaluated.GetProperty("evaluatedValue").GetProperty("value").GetString().ShouldBe("fallback");
    }

    [Fact]
    public async Task ReportsTheRuleShareAndVariationOfARollout()
    {
        await using var client = await ClientWithVariationsAsync();

        client.GetValue("checkout-experiment", "in-code", new Context { Id = "u582" });
        await FlushAsync(client);

        var evaluated = Evaluations()[0].GetProperty("event");
        evaluated.GetProperty("ruleId").GetString().ShouldBe("rule-rollout");
        evaluated.GetProperty("shareId").GetString().ShouldBe("share-treatment");
        evaluated.GetProperty("variationId").GetString().ShouldBe("variation-treatment");
    }

    [Fact]
    public async Task ReportsTheRuleShareAndVariationOfAnEvaluationReadThroughEvaluate()
    {
        await using var client = await ClientWithVariationsAsync();

        client.Evaluate("checkout-experiment", "in-code", new Context { Id = "u582" });
        await FlushAsync(client);

        var evaluated = Evaluations()[0].GetProperty("event");
        evaluated.GetProperty("key").GetString().ShouldBe("checkout-experiment");
        evaluated.GetProperty("ruleId").GetString().ShouldBe("rule-rollout");
        evaluated.GetProperty("shareId").GetString().ShouldBe("share-treatment");
        evaluated.GetProperty("variationId").GetString().ShouldBe("variation-treatment");
    }

    [Fact]
    public async Task ReportsTheVariationAloneForARuleServingOneValue()
    {
        await using var client = await ClientWithVariationsAsync();

        client.GetValue("greeting-by-plan", "in-code", new Context { Id = "user-1", Traits = { ["plan"] = "pro" } });
        await FlushAsync(client);

        var evaluated = Evaluations()[0].GetProperty("event");
        evaluated.GetProperty("variationId").GetString().ShouldBe("variation-welcome");
        evaluated.TryGetProperty("ruleId", out _).ShouldBeFalse();
        evaluated.TryGetProperty("shareId", out _).ShouldBeFalse();
    }

    [Fact]
    public async Task ReportsTheVariationAloneForTheDefaultTargetingRuleValue()
    {
        await using var client = await ClientWithVariationsAsync();

        client.GetValue("greeting-by-plan", "in-code", new Context { Id = "user-1" });
        await FlushAsync(client);

        var evaluated = Evaluations()[0].GetProperty("event");
        evaluated.GetProperty("variationId").GetString().ShouldBe("variation-hello");
        evaluated.TryGetProperty("ruleId", out _).ShouldBeFalse();
        evaluated.TryGetProperty("shareId", out _).ShouldBeFalse();
    }

    [Fact]
    public async Task ReportsTheRuleAndShareWithoutAVariationForARolloutOfAConfigWithoutVariations()
    {
        await using var client = await ClientWithVariationsAsync();

        client.GetValue("rolled-out-flag", false, new Context { Id = "user-1" });
        await FlushAsync(client);

        var evaluated = Evaluations()[0].GetProperty("event");
        evaluated.GetProperty("ruleId").GetString().ShouldBe("rule-flag-rollout");
        evaluated.GetProperty("shareId").GetString().ShouldBe("share-on");
        evaluated.TryGetProperty("variationId", out _).ShouldBeFalse();
    }

    [Fact]
    public async Task ReportsNoRuleShareOrVariationWhenTheInCodeDefaultValueIsReturned()
    {
        await using var client = await ClientWithVariationsAsync();

        client.GetValue("checkout-experiment", 7, new Context { Id = "u582" });
        await FlushAsync(client);

        var evaluated = Evaluations()[0].GetProperty("event");
        evaluated.GetProperty("usedDefault").GetBoolean().ShouldBeTrue();
        evaluated.TryGetProperty("ruleId", out _).ShouldBeFalse();
        evaluated.TryGetProperty("shareId", out _).ShouldBeFalse();
        evaluated.TryGetProperty("variationId", out _).ShouldBeFalse();
    }

    [Fact]
    public async Task ReportsASkippedRolloutWithTheVariationOfTheDefaultTargetingRuleValue()
    {
        await using var client = await ClientWithVariationsAsync();

        client.GetValue("checkout-experiment", "in-code", new Context { Name = "Ada" });
        await FlushAsync(client);

        var evaluated = Evaluations()[0].GetProperty("event");
        evaluated.GetProperty("evaluationReason").GetString().ShouldBe("rollout-skipped-no-identifier");
        evaluated.GetProperty("usedDefault").GetBoolean().ShouldBeFalse();
        evaluated.GetProperty("evaluatedValue").GetProperty("value").GetString().ShouldBe("control");
        evaluated.GetProperty("evaluatedValueId").GetString().ShouldBe("value-control");
        evaluated.GetProperty("variationId").GetString().ShouldBe("variation-control");
        evaluated.TryGetProperty("ruleId", out _).ShouldBeFalse();
        evaluated.TryGetProperty("shareId", out _).ShouldBeFalse();
    }

    [Fact]
    public async Task CountsEvaluationsOfTheSameShareTogetherAndOfAnotherShareApart()
    {
        await using var client = await ClientWithVariationsAsync();

        client.GetValue("checkout-experiment", "in-code", new Context { Id = "u582", Anonymous = true });
        client.GetValue("checkout-experiment", "in-code", new Context { Id = "u582", Anonymous = true });
        client.GetValue("checkout-experiment", "in-code", new Context { Id = "user-1", Anonymous = true });
        await FlushAsync(client);

        var counts = Evaluations()
            .Select(entry => (entry.GetProperty("event").GetProperty("shareId").GetString(), entry.GetProperty("count").GetInt32()))
            .OrderBy(entry => entry.Item1, StringComparer.Ordinal);
        counts.ShouldBe([("share-control", 1), ("share-treatment", 2)]);
    }

    [Fact]
    public async Task CapturesTheContextAConfigWasEvaluatedAgainst()
    {
        await using var client = Client();
        await client.InitializeAsync(TestContext.Current.CancellationToken);

        client.GetValue(
            "temporary-feature-flag",
            false,
            new Context { Id = "user-1", Name = "Ada", Traits = { ["plan"] = "pro" } });
        await FlushAsync(client);

        var captured = Payload().GetProperty("discreteEvents").GetProperty("capturedContexts")[0];
        captured.GetProperty("id").GetString().ShouldBe("user-1");
        captured.GetProperty("traits").GetProperty("plan").GetString().ShouldBe("pro");
        Evaluations()[0].GetProperty("event").GetProperty("contextId").GetString().ShouldBe("user-1");
    }

    [Fact]
    public async Task CapturesAUserAndADeviceSharingAnIdentifierAsTwoContexts()
    {
        await using var client = Client();
        await client.InitializeAsync(TestContext.Current.CancellationToken);

        client.GetValue("integer-config", 0, new Context { Id = "42", Name = "Ada" });
        client.GetValue("integer-config", 0, new Context { Id = "42", Kind = "device", Name = "Kitchen tablet" });
        await FlushAsync(client);

        var captured = Payload().GetProperty("discreteEvents").GetProperty("capturedContexts");
        captured.GetArrayLength().ShouldBe(2);
        captured[0].GetProperty("id").GetString().ShouldBe("42");
        captured[0].GetProperty("kind").GetString().ShouldBe("user");
        captured[0].GetProperty("name").GetString().ShouldBe("Ada");
        captured[1].GetProperty("id").GetString().ShouldBe("42");
        captured[1].GetProperty("kind").GetString().ShouldBe("device");
        captured[1].GetProperty("name").GetString().ShouldBe("Kitchen tablet");
        Evaluations().Select(entry => entry.GetProperty("event"))
            .Select(evaluated => (evaluated.GetProperty("contextId").GetString(), evaluated.GetProperty("contextKind").GetString()))
            .ShouldBe([("42", "user"), ("42", "device")]);
    }

    [Fact]
    public async Task CountsEveryEvaluationSuppliedAContextWithAnInvalidKind()
    {
        await using var client = Client();
        await client.InitializeAsync(TestContext.Current.CancellationToken);
        var invalid = new Context { Id = "user-1", Kind = "Device" };
        var notified = new List<string>();
        client.Watch("day-of-the-week-config", "unused", notified.Add, invalid);

        client.GetValue("integer-config", 0, invalid);
        client.GetValue("temporary-feature-flag", false, invalid);
        client.GetAllConfigs(invalid);
        _server.Push(SampleConfigs.DayOfTheWeek("Friday"));
        await WaitAsync(() => notified.Count == 1);
        await FlushAsync(client);

        var entry = InvalidContexts().ShouldHaveSingleItem();
        entry.GetProperty("count").GetInt32().ShouldBe(4);
        entry.GetProperty("event").GetProperty("reason").GetString().ShouldBe("invalid-context-kind");
        entry.GetProperty("event").GetProperty("kindSample").GetString().ShouldBe("Device");
        DateTimeOffset.Parse(entry.GetProperty("startTime").GetString()!, CultureInfo.InvariantCulture)
            .ShouldBeLessThanOrEqualTo(
                DateTimeOffset.Parse(entry.GetProperty("endTime").GetString()!, CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task ReportsTwentyKindSamplesAndCountsFurtherSubmissionsWithoutOne()
    {
        await using var client = Client();
        await client.InitializeAsync(TestContext.Current.CancellationToken);

        for (var index = 0; index < 25; index++)
        {
            client.GetAllConfigs(new Context { Kind = $"Kind-{index}" });
        }

        client.GetAllConfigs(new Context { Kind = "Kind-0" });
        client.GetAllConfigs(new Context { Kind = "Kind-24" });
        await FlushAsync(client);

        var entries = InvalidContexts();
        entries.Length.ShouldBe(21);
        entries.Take(20).Select(entry => entry.GetProperty("event").GetProperty("kindSample").GetString())
            .ShouldBe(Enumerable.Range(0, 20).Select(index => $"Kind-{index}"));
        entries[0].GetProperty("count").GetInt32().ShouldBe(2);
        entries[1].GetProperty("count").GetInt32().ShouldBe(1);
        entries[20].GetProperty("event").TryGetProperty("kindSample", out _).ShouldBeFalse();
        entries[20].GetProperty("event").GetProperty("reason").GetString().ShouldBe("invalid-context-kind");
        entries[20].GetProperty("count").GetInt32().ShouldBe(6);
    }

    [Fact]
    public async Task CutsAKindSampleTo128CharactersWithoutSplittingOne()
    {
        await using var client = Client();
        await client.InitializeAsync(TestContext.Current.CancellationToken);
        var emoji = char.ConvertFromUtf32(0x1F600);

        client.GetAllConfigs(new Context { Kind = new string('K', 129) });
        client.GetAllConfigs(new Context { Kind = new string('K', 127) + emoji + "x" });
        await FlushAsync(client);

        InvalidContexts().Select(entry => entry.GetProperty("event").GetProperty("kindSample").GetString())
            .ShouldBe([new string('K', 128), new string('K', 127) + emoji]);
    }

    [Fact]
    public async Task CountsAnInvalidContextGivenToGetAllConfigsBeforeTheClientIsReady()
    {
        var client = Client();

        client.GetAllConfigs(new Context { Kind = "Device" }).ShouldBeEmpty();
        await FlushAsync(client);

        InvalidContexts().ShouldHaveSingleItem().GetProperty("count").GetInt32().ShouldBe(1);
    }

    [Fact]
    public async Task SendsAReportHoldingOnlyInvalidContexts()
    {
        await using var client = Client();
        await client.InitializeAsync(TestContext.Current.CancellationToken);

        client.GetAllConfigs(new Context { Kind = "Device" });
        await FlushAsync(client);

        Evaluations().ShouldBeEmpty();
        InvalidContexts().ShouldHaveSingleItem().GetProperty("count").GetInt32().ShouldBe(1);
    }

    [Fact]
    public async Task NeverReportsTheIdentifierNameOrTraitsOfAContextWithAnInvalidKind()
    {
        await using var client = Client();
        await client.InitializeAsync(TestContext.Current.CancellationToken);

        client.GetValue(
            "integer-config",
            0,
            new Context { Id = "secret-id", Kind = "Device", Name = "Secret Name", Traits = { ["plan"] = "secret-plan" } });
        await FlushAsync(client);

        var body = _server.Bodies[_server.Paths.IndexOf("/server/telemetry/v1")];
        body.ShouldNotContain("secret-id");
        body.ShouldNotContain("Secret Name");
        body.ShouldNotContain("secret-plan");
        Payload().GetProperty("discreteEvents").GetProperty("capturedContexts").GetArrayLength().ShouldBe(0);
        Evaluations()[0].GetProperty("event").TryGetProperty("contextKind", out _).ShouldBeFalse();
        var entry = InvalidContexts().ShouldHaveSingleItem();
        entry.EnumerateObject().Select(property => property.Name).ShouldBe(["startTime", "endTime", "count", "event"]);
        entry.GetProperty("event").EnumerateObject().Select(property => property.Name).ShouldBe(["reason", "kindSample"]);
    }

    [Fact]
    public async Task EvaluatesWithAContextWhoseTraitsAre65537BytesOfJsonLogsNothingReportsTraitsTooLargeAndDoesNotCaptureTheContext()
    {
        var loggerFactory = new CapturingLoggerFactory();
        await using var client = Client(loggerFactory: loggerFactory);
        await client.InitializeAsync(TestContext.Current.CancellationToken);
        var note = new string('x', 65_537 - """{"plan":"enterprise","note":""}""".Length);

        var enabled = client.GetValue(
            "temporary-feature-flag", false, new Context { Id = "42", Traits = { ["plan"] = "enterprise", ["note"] = note } });
        await FlushAsync(client);

        enabled.ShouldBeTrue();
        loggerFactory.Logger.Entries.Where(entry => entry.Level >= LogLevel.Warning).ShouldBeEmpty();
        Payload().GetProperty("discreteEvents").GetProperty("capturedContexts").GetArrayLength().ShouldBe(0);
        var invalidContext = InvalidContexts().ShouldHaveSingleItem();
        invalidContext.GetProperty("count").GetInt32().ShouldBe(1);
        invalidContext.GetProperty("event").GetRawText().ShouldBe("""{"reason":"traits-too-large"}""");
        var evaluation = Evaluations().ShouldHaveSingleItem();
        evaluation.GetProperty("count").GetInt32().ShouldBe(1);
        evaluation.GetProperty("event").GetProperty("contextId").GetString().ShouldBe("42");
        evaluation.GetProperty("event").GetProperty("evaluatedValue").GetProperty("value").GetString().ShouldBe("true");
    }

    [Fact]
    public async Task EvaluatesWithAContextOverTheIdentifierLimitLogsNothingAndReportsTheEvaluationWithoutCapturingTheContext()
    {
        var identifierOf257Characters = new string('7', 257);
        _server.Bundle = """
            {"kind": "full", "timestamp": "2026-08-01T12:00:00.000Z", "configs": {
              "greeting": {"id": "id-greeting", "key": "greeting", "type": "string", "target": {
                "defaultValue": "hello", "defaultValueId": "dv-greeting", "rules": [
                  {"id": "r-long-identifier", "type": "conditional", "order": 1, "value": "hello long identifier", "valueId": "rv-long-identifier",
                   "conditions": [{"id": "c-long-identifier", "kind": "attribute", "attribute": "identifier", "operator": "=",
                                   "targetType": "text", "targetValues": ["IDENTIFIER-OF-257-CHARACTERS"]}]}]}}}}
            """.Replace("IDENTIFIER-OF-257-CHARACTERS", identifierOf257Characters, StringComparison.Ordinal);
        var loggerFactory = new CapturingLoggerFactory();
        await using var client = Client(loggerFactory: loggerFactory);
        await client.InitializeAsync(TestContext.Current.CancellationToken);

        var greeting = client.GetValue("greeting", "in-code default", new Context { Id = identifierOf257Characters });
        await FlushAsync(client);

        greeting.ShouldBe("hello long identifier");
        loggerFactory.Logger.Entries.Where(entry => entry.Level >= LogLevel.Warning).ShouldBeEmpty();
        Payload().GetProperty("discreteEvents").GetProperty("capturedContexts").GetArrayLength().ShouldBe(0);
        var invalidContext = InvalidContexts().ShouldHaveSingleItem();
        invalidContext.GetProperty("count").GetInt32().ShouldBe(1);
        invalidContext.GetProperty("event").GetRawText().ShouldBe("""{"reason":"identifier-too-long"}""");
        var evaluation = Evaluations().ShouldHaveSingleItem();
        evaluation.GetProperty("count").GetInt32().ShouldBe(1);
        evaluation.GetProperty("event").GetProperty("contextId").GetString().ShouldBe(identifierOf257Characters);
        evaluation.GetProperty("event").GetProperty("evaluatedValue").GetProperty("value").GetString()
            .ShouldBe("hello long identifier");
    }

    [Fact]
    public async Task CollapsesTheSameEvaluationMadeOverAndOver()
    {
        await using var client = Client();
        await client.InitializeAsync(TestContext.Current.CancellationToken);

        for (var index = 0; index < 5; index++)
        {
            client.GetValue("integer-config", 0);
        }

        await FlushAsync(client);

        Evaluations().Length.ShouldBe(1);
        Evaluations()[0].GetProperty("count").GetInt32().ShouldBe(5);
    }

    // A JSON config is always reported by ID: the document itself is too large to be worth
    // sending on every evaluation.
    [Fact]
    public async Task ReportsAJsonConfigByItsId()
    {
        await using var client = Client();
        await client.InitializeAsync(TestContext.Current.CancellationToken);

        client.GetValue("json-value-config", default(JsonElement));
        await FlushAsync(client);

        var evaluated = Evaluations()[0].GetProperty("event").GetProperty("evaluatedValue");
        evaluated.TryGetProperty("value", out _).ShouldBeFalse();
        evaluated.GetProperty("valueId").GetString().ShouldNotBeNullOrEmpty();
    }

    [Fact]
    public async Task ReportsAnEvaluationAWatchWasNotifiedOf()
    {
        await using var client = Client();
        await client.InitializeAsync(TestContext.Current.CancellationToken);
        client.Watch("day-of-the-week-config", "unused", _ => { });

        _server.Push(SampleConfigs.DayOfTheWeek("Friday"));
        await WaitAsync(() => client.GetValue("day-of-the-week-config", "unused") == "Friday");
        await FlushAsync(client);

        Evaluations().ShouldContain(entry =>
            entry.GetProperty("event").GetProperty("key").GetString() == "day-of-the-week-config");
    }

    [Fact]
    public async Task SendsNothingWhenTheApplicationEvaluatedNothing()
    {
        var client = Client();
        await client.InitializeAsync(TestContext.Current.CancellationToken);

        await client.DisposeAsync();

        _server.Paths.ShouldNotContain("/server/telemetry/v1");
    }

    [Fact]
    public async Task IdentifiesTheSdkAndTheKeyItReportsFor()
    {
        await using var client = Client();
        await client.InitializeAsync(TestContext.Current.CancellationToken);

        client.GetValue("integer-config", 0);
        await FlushAsync(client);

        Payload().GetProperty("serverSdkKey").GetString().ShouldBe("sdk-key");
        Payload().GetProperty("metaContext").GetProperty("sdkName").GetString()
            .ShouldBe("dotnet-server-sdk");
    }

    [Fact]
    public async Task ReportsTheApplicationNameAndVersionItWasBuiltWith()
    {
        await using var client = Client(metadata: new Metadata { AppName = "checkout", AppVersion = "1.2.3" });
        await client.InitializeAsync(TestContext.Current.CancellationToken);

        client.GetValue("integer-config", 0);
        await FlushAsync(client);

        var metaContext = Payload().GetProperty("metaContext");
        metaContext.GetProperty("appName").GetString().ShouldBe("checkout");
        metaContext.GetProperty("appVersion").GetString().ShouldBe("1.2.3");
    }

    [Fact]
    public async Task LeavesOutTheApplicationNameAndVersionWhenNotBuiltWithAny()
    {
        await using var client = Client();
        await client.InitializeAsync(TestContext.Current.CancellationToken);

        client.GetValue("integer-config", 0);
        await FlushAsync(client);

        var metaContext = Payload().GetProperty("metaContext");
        metaContext.TryGetProperty("appName", out _).ShouldBeFalse();
        metaContext.TryGetProperty("appVersion", out _).ShouldBeFalse();
    }

    [Fact]
    public async Task ReportsUnderAWrappersIdentityWhenBuiltForOne()
    {
        var wrapper = SdkIdentity.For("dotnet-test-wrapper", typeof(TelemetryIntegrationTests).Assembly);
        await using var client = Client(identity: wrapper);
        await client.InitializeAsync(TestContext.Current.CancellationToken);

        client.GetValue("integer-config", 0);
        await FlushAsync(client);

        var metaContext = Payload().GetProperty("metaContext");
        metaContext.GetProperty("sdkName").GetString().ShouldBe("dotnet-test-wrapper");
        metaContext.GetProperty("sdkVersion").GetString().ShouldBe(wrapper.Version);
    }

    // Nothing closes the client here: the report has to arrive because the interval came round.
    [Fact]
    public async Task ReportsOnTheIntervalWithoutWaitingToBeClosed()
    {
        await using var client = Client(flushInterval: TimeSpan.FromMilliseconds(50));
        await client.InitializeAsync(TestContext.Current.CancellationToken);

        client.GetValue("integer-config", 0);

        // Sooner than the default interval's first report could arrive, so a report this quick can
        // only be the configured one.
        await WaitAsync(
            () => _server.Paths.Contains("/server/telemetry/v1"), TimeSpan.FromSeconds(2));
    }

    // The interval is far away, so only closing can produce a report.
    [Fact]
    public async Task ReportsWhatIsLeftWhenTheClientIsClosed()
    {
        var client = Client(flushInterval: TimeSpan.FromMinutes(5));
        await client.InitializeAsync(TestContext.Current.CancellationToken);
        client.GetValue("integer-config", 0);

        await client.DisposeAsync();

        await WaitAsync(() => _server.Paths.Contains("/server/telemetry/v1"));
        Evaluations().Length.ShouldBe(1);
    }

    // A container that disposes synchronously has to report too, or shutting down quietly drops
    // everything the application evaluated since the last interval.
    [Fact]
    public async Task ReportsWhatIsLeftWhenTheClientIsDisposedSynchronously()
    {
        var client = Client(flushInterval: TimeSpan.FromMinutes(5));
        await client.InitializeAsync(TestContext.Current.CancellationToken);
        client.GetValue("integer-config", 0);

        client.Dispose();

        // Sooner than the collector's own first report would arrive, so only the close can have
        // produced it.
        await WaitAsync(
            () => _server.Paths.Contains("/server/telemetry/v1"), TimeSpan.FromSeconds(2));
        Evaluations().Length.ShouldBe(1);
    }

    // Closing is a single transition however many callers race for it: two of them getting past
    // the check would each tear the same connection down.
    [Fact]
    public async Task ClosesOnceWhenSeveralThreadsDisposeAtOnce()
    {
        var loggerFactory = new CapturingLoggerFactory();
        var client = Client(flushInterval: TimeSpan.FromMinutes(5), loggerFactory: loggerFactory);
        await client.InitializeAsync(TestContext.Current.CancellationToken);
        client.GetValue("integer-config", 0);

        using var start = new Barrier(8);
        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(async () =>
        {
            start.SignalAndWait();
            await client.DisposeAsync();
        })));

        loggerFactory.Logger.Entries
            .Count(entry => entry.Message.Contains("has been closed", StringComparison.Ordinal))
            .ShouldBe(1);
    }

    [Fact]
    public async Task DropsTheOldestEvaluationsOnceTheQueueLimitIsReached()
    {
        var client = Client(eventQueueLimit: TelemetryOptions.MinEventQueueLimit);
        await client.InitializeAsync(TestContext.Current.CancellationToken);

        // Seventy of the hundred are kept for evaluations, so ten of these are dropped.
        for (var index = 0; index < 80; index++)
        {
            client.GetValue("integer-config", index);
        }

        await client.DisposeAsync();

        await WaitAsync(() => _server.Paths.Contains("/server/telemetry/v1"));
        Payload().GetProperty("droppedEvents").GetProperty("evaluatedConfig").GetInt32().ShouldBe(10);
    }

    public void Dispose() => _server.Dispose();

    private ConfigDirectorClient Client(
        TimeSpan? flushInterval = null,
        int eventQueueLimit = TelemetryOptions.DefaultEventQueueLimit,
        CapturingLoggerFactory? loggerFactory = null,
        SdkIdentity? identity = null,
        Metadata? metadata = null)
    {
        var options = new ConfigDirectorClientOptions { Metadata = metadata };
        _server.Attach(options);
        if (loggerFactory is not null)
        {
            options.LoggerFactory = loggerFactory;
        }

        options.Telemetry.FlushInterval = flushInterval ?? TimeSpan.FromMinutes(5);
        options.Telemetry.EventQueueLimit = eventQueueLimit;
        return new ConfigDirectorClient("sdk-key", options, identity ?? SdkIdentity.ServerSdk);
    }

    private async Task<ConfigDirectorClient> ClientWithVariationsAsync()
    {
        _server.Bundle = SampleConfigs.Variations;
        var client = Client();
        await client.InitializeAsync(TestContext.Current.CancellationToken);
        return client;
    }

    // Closing reports whatever is left, which is how a test asks for a report without waiting on
    // the interval.
    private async Task FlushAsync(ConfigDirectorClient client)
    {
        await client.DisposeAsync();
        await WaitAsync(() => _server.Paths.Contains("/server/telemetry/v1"));
    }

    private static async Task WaitAsync(Func<bool> until, TimeSpan? within = null)
    {
        var deadline = DateTime.UtcNow.Add(within ?? TimeSpan.FromSeconds(5));
        while (!until() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        until().ShouldBeTrue("the telemetry report never arrived");
    }

    private JsonElement Payload() =>
        JsonDocument.Parse(_server.Bodies[_server.Paths.IndexOf("/server/telemetry/v1")])
            .RootElement.Clone();

    private JsonElement[] InvalidContexts() =>
        [.. Payload().GetProperty("aggregatedEvents").GetProperty("invalidContext").EnumerateArray()];

    private JsonElement[] Evaluations() =>
        [.. Payload().GetProperty("aggregatedEvents").GetProperty("evaluatedConfig").EnumerateArray()];
}
