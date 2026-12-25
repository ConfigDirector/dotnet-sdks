using System.Net;
using System.Text.Json;
using ConfigDirector.Tests.Integration;
using OpenFeature.Constant;
using OpenFeature.Error;
using OpenFeature.Model;
using OpenFeatureValue = OpenFeature.Model.Value;

namespace ConfigDirector.OpenFeature.Tests;

public sealed class ConfigDirectorProviderTests : IAsyncDisposable
{
    private static readonly TimeSpan Timeout = SdkServer.PatientTimeout;

    private static readonly EvaluationContext InTheTreatmentShare =
        EvaluationContext.Builder().SetTargetingKey("u582").Build();

    private static readonly string NewCheckoutForAna =
        Bundles.Config("new-checkout", "boolean", "false", Bundles.Rule("identifier", null, "ana", "true"));

    private const string ExpressPayRequiringNewCheckout = """
        "express-pay":{"id":"id-express-pay","key":"express-pay","type":"boolean","target":{"defaultValue":"true",
          "defaultValueId":"value-id-express-pay-enabled","rules":[],
          "prerequisites":[{"configId":"id-new-checkout","operator":"is one of","targetValues":["true"]}],
          "prerequisitesNotMetValue":"false","prerequisitesNotMetValueId":"value-id-express-pay-not-met"}}
        """;

    private readonly SdkServer _server = new();
    private readonly List<ConfigDirectorProvider> _providers = [];

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ResolvesEachFlagTypeOnceTheProviderIsReady()
    {
        var provider = await ReadyAsync(Bundles.Of(
            Bundles.Config("show-banner", "boolean", "true"),
            Bundles.Config("greeting", "string", "\"Bye\""),
            Bundles.Config("max-items", "integer", "42"),
            Bundles.Config("rate", "float", "1.5"),
            Bundles.Config("settings", "json", "{\"theme\":\"dark\",\"sizes\":[1,2.5],\"extra\":null}"),
            Bundles.Config("tags", "json", "[\"a\",\"b\"]")));

        (await provider.ResolveBooleanValueAsync("show-banner", false, null, Cancellation)).Value.ShouldBeTrue();
        (await provider.ResolveStringValueAsync("greeting", "Hello", null, Cancellation)).Value.ShouldBe("Bye");
        (await provider.ResolveIntegerValueAsync("max-items", 0, null, Cancellation)).Value.ShouldBe(42);
        (await provider.ResolveDoubleValueAsync("rate", 0.0, null, Cancellation)).Value.ShouldBe(1.5);

        var settings = (await provider.ResolveStructureValueAsync("settings", new OpenFeatureValue(Structure.Empty), null, Cancellation)).Value;
        settings.AsStructure!.GetValue("theme").AsString.ShouldBe("dark");
        settings.AsStructure.GetValue("sizes").AsList.ShouldBe([new OpenFeatureValue(1), new OpenFeatureValue(2.5)]);
        settings.AsStructure.GetValue("extra").IsNull.ShouldBeTrue();

        var tags = (await provider.ResolveStructureValueAsync("tags", new OpenFeatureValue(new List<OpenFeatureValue>()), null, Cancellation)).Value;
        tags.AsList.ShouldBe([new OpenFeatureValue("a"), new OpenFeatureValue("b")]);

        _server.Bodies[0].ShouldContain("\"serverSdkKey\":\"sdk-key\"");
    }

    [Fact]
    public async Task ReadsAWholeNumberAsADouble()
    {
        var provider = await ReadyAsync(Bundles.Of(Bundles.Config("max-items", "integer", "42")));

        (await provider.ResolveDoubleValueAsync("max-items", 0.0, null, Cancellation)).Value.ShouldBe(42.0);
    }

    [Fact]
    public async Task ReportsAMatchWithTheValueIdAsTheVariant()
    {
        var provider = await ReadyAsync(Bundles.Of(Bundles.Config("greeting", "string", "\"Bye\"")));

        var details = await provider.ResolveStringValueAsync("greeting", "Hello", null, Cancellation);

        details.Value.ShouldBe("Bye");
        details.FlagKey.ShouldBe("greeting");
        details.Reason.ShouldBe(Reason.TargetingMatch);
        details.Variant.ShouldBe("dv-greeting");
        details.ErrorType.ShouldBe(ErrorType.None);
        details.ErrorMessage.ShouldBeNull();
    }

    [Fact]
    public async Task ReportsTheVariationNameAsTheVariantOnAnExperiment()
    {
        var provider = await ReadyAsync(SampleConfigs.Variations);

        var details = await provider.ResolveStringValueAsync("checkout-experiment", "in-code", InTheTreatmentShare, Cancellation);

        details.Value.ShouldBe("treatment");
        details.Reason.ShouldBe(Reason.TargetingMatch);
        details.Variant.ShouldBe("Treatment");
        details.ErrorType.ShouldBe(ErrorType.None);
    }

    [Fact]
    public async Task ReportsTheVariationNameAsTheVariantOfAStructure()
    {
        var provider = await ReadyAsync(SampleConfigs.Variations);

        var details = await provider.ResolveStructureValueAsync("settings", new OpenFeatureValue(Structure.Empty), null, Cancellation);

        details.Value.AsStructure!.GetValue("name").AsString.ShouldBe("checkout");
        details.Reason.ShouldBe(Reason.TargetingMatch);
        details.Variant.ShouldBe("Settings");
    }

    [Fact]
    public async Task ReportsTheValueIdAsTheVariantOnAnUnnamedVariation()
    {
        var provider = await ReadyAsync(SampleConfigs.Variations);

        var details = await provider.ResolveStringValueAsync("unnamed-experiment", "in-code", null, Cancellation);

        details.Value.ShouldBe("only");
        details.Variant.ShouldBe("value-only");
    }

    [Fact]
    public async Task ReportsTheValueIdAsTheVariantOnARolloutOfAFlag()
    {
        var provider = await ReadyAsync(SampleConfigs.Variations);

        var details = await provider.ResolveBooleanValueAsync("rolled-out-flag", false, InTheTreatmentShare, Cancellation);

        details.Value.ShouldBeTrue();
        details.Reason.ShouldBe(Reason.TargetingMatch);
        details.Variant.ShouldBe("value-on");
    }

    [Fact]
    public async Task ResolvesASkippedRolloutToTheDefaultTargetingRuleValueWithTheReasonDefault()
    {
        var provider = await ReadyAsync(SampleConfigs.Variations);

        var details = await provider.ResolveStringValueAsync("checkout-experiment", "in-code", null, Cancellation);

        details.Value.ShouldBe("control");
        details.Reason.ShouldBe(Reason.Default);
        details.Variant.ShouldBe("Control");
        details.ErrorType.ShouldBe(ErrorType.None);
        details.ErrorMessage.ShouldBeNull();
    }

    [Fact]
    public async Task ResolvesASkippedRolloutOfAFlagWithTheValueIdAsTheVariant()
    {
        var provider = await ReadyAsync(SampleConfigs.Variations);
        var withoutTargetingKey = EvaluationContext.Builder().Set("name", "Ada").Build();

        var details = await provider.ResolveBooleanValueAsync("rolled-out-flag", true, withoutTargetingKey, Cancellation);

        details.Value.ShouldBeFalse();
        details.Reason.ShouldBe(Reason.Default);
        details.Variant.ShouldBe("value-off");
    }

    [Fact]
    public async Task ResolvesAContextThatFailsAPrerequisiteToTheNotMetValueWithTheReasonDefault()
    {
        var provider = await ReadyAsync(Bundles.Of(NewCheckoutForAna, ExpressPayRequiringNewCheckout));

        var details = await provider.ResolveBooleanValueAsync("express-pay", true, WithTargetingKey("cleo"), Cancellation);

        details.FlagKey.ShouldBe("express-pay");
        details.Value.ShouldBeFalse();
        details.Reason.ShouldBe(Reason.Default);
        details.Variant.ShouldBe("value-id-express-pay-not-met");
        details.ErrorType.ShouldBe(ErrorType.None);
        details.ErrorMessage.ShouldBeNull();
    }

    [Fact]
    public async Task ResolvesAContextThatMeetsAPrerequisiteToTheValueTheTargetingRulesServeWithAMatch()
    {
        var provider = await ReadyAsync(Bundles.Of(NewCheckoutForAna, ExpressPayRequiringNewCheckout));

        var details = await provider.ResolveBooleanValueAsync("express-pay", false, WithTargetingKey("ana"), Cancellation);

        details.Value.ShouldBeTrue();
        details.Reason.ShouldBe(Reason.TargetingMatch);
        details.Variant.ShouldBe("value-id-express-pay-enabled");
        details.ErrorType.ShouldBe(ErrorType.None);
    }

    [Fact]
    public async Task ReportsNoVariantWhenTheValueOfAnExperimentDoesNotMatchTheRequestedType()
    {
        var provider = await ReadyAsync(SampleConfigs.Variations);

        var details = await provider.ResolveIntegerValueAsync("checkout-experiment", 7, InTheTreatmentShare, Cancellation);

        details.Value.ShouldBe(7);
        details.ErrorType.ShouldBe(ErrorType.TypeMismatch);
        details.Variant.ShouldBeNull();
    }

    [Fact]
    public async Task SendsTheRuleShareAndVariationOfAnEvaluationToConfigDirector()
    {
        var provider = await ReadyAsync(SampleConfigs.Variations);

        await provider.ResolveStringValueAsync("checkout-experiment", "in-code", InTheTreatmentShare, Cancellation);
        await provider.ShutdownAsync(Cancellation);

        var evaluated = await FirstReportedEvaluationAsync();
        evaluated.GetProperty("ruleId").GetString().ShouldBe("rule-rollout");
        evaluated.GetProperty("shareId").GetString().ShouldBe("share-treatment");
        evaluated.GetProperty("variationId").GetString().ShouldBe("variation-treatment");
    }

    [Fact]
    public async Task SendsTheRuleShareAndVariationOfAStructureReadThatReturnedTheValue()
    {
        var provider = await ReadyAsync(SampleConfigs.Variations);

        await provider.ResolveStructureValueAsync("settings", new OpenFeatureValue(Structure.Empty), InTheTreatmentShare, Cancellation);
        await provider.ShutdownAsync(Cancellation);

        var evaluated = await FirstReportedEvaluationAsync();
        evaluated.GetProperty("usedDefault").GetBoolean().ShouldBeFalse();
        evaluated.GetProperty("evaluationReason").GetString().ShouldBe("found-match");
        evaluated.GetProperty("variationId").GetString().ShouldBe("variation-settings");
    }

    [Fact]
    public async Task SendsNoRuleShareOrVariationWhenAStructureDefaultIsReturnedForAnotherShape()
    {
        var provider = await ReadyAsync(SampleConfigs.Variations);

        var details = await provider.ResolveStructureValueAsync("count-experiment", new OpenFeatureValue(Structure.Empty), InTheTreatmentShare, Cancellation);
        await provider.ShutdownAsync(Cancellation);

        details.ErrorType.ShouldBe(ErrorType.TypeMismatch);
        details.Variant.ShouldBeNull();
        var evaluated = await FirstReportedEvaluationAsync();
        evaluated.GetProperty("usedDefault").GetBoolean().ShouldBeTrue();
        evaluated.GetProperty("evaluationReason").GetString().ShouldBe("invalid-json");
        evaluated.TryGetProperty("ruleId", out _).ShouldBeFalse();
        evaluated.TryGetProperty("shareId", out _).ShouldBeFalse();
        evaluated.TryGetProperty("variationId", out _).ShouldBeFalse();
    }

    [Fact]
    public async Task SendsNoVariationWhenAListDefaultIsReturnedForAnotherShape()
    {
        var provider = await ReadyAsync(SampleConfigs.Variations);

        var details = await provider.ResolveStructureValueAsync("settings", new OpenFeatureValue(new List<OpenFeatureValue>()), null, Cancellation);
        await provider.ShutdownAsync(Cancellation);

        details.ErrorType.ShouldBe(ErrorType.TypeMismatch);
        var evaluated = await FirstReportedEvaluationAsync();
        evaluated.GetProperty("usedDefault").GetBoolean().ShouldBeTrue();
        evaluated.TryGetProperty("variationId", out _).ShouldBeFalse();
    }

    [Fact]
    public async Task ReturnsTheDefaultWithFlagNotFoundForAConfigTheServerDidNotSend()
    {
        var provider = await ReadyAsync(Bundles.Of());

        var details = await provider.ResolveBooleanValueAsync("missing-flag", true, null, Cancellation);

        details.Value.ShouldBeTrue();
        details.Reason.ShouldBe(Reason.Error);
        details.ErrorType.ShouldBe(ErrorType.FlagNotFound);
        details.ErrorMessage!.ShouldContain("missing-flag");
        (await provider.ResolveStringValueAsync("missing-flag", "fallback", null, Cancellation)).Value.ShouldBe("fallback");
        (await provider.ResolveIntegerValueAsync("missing-flag", 7, null, Cancellation)).Value.ShouldBe(7);
    }

    [Fact]
    public async Task ReturnsTheDefaultWithTypeMismatchForAValueOfAnotherType()
    {
        var provider = await ReadyAsync(Bundles.Of(Bundles.Config("greeting", "string", "\"Bye\"")));

        var number = await provider.ResolveIntegerValueAsync("greeting", 7, null, Cancellation);
        var structure = await provider.ResolveStructureValueAsync("greeting", new OpenFeatureValue(Structure.Empty), null, Cancellation);

        number.Value.ShouldBe(7);
        number.Reason.ShouldBe(Reason.Error);
        number.ErrorType.ShouldBe(ErrorType.TypeMismatch);
        number.ErrorMessage!.ShouldContain("greeting");
        number.ErrorMessage!.ShouldContain("invalid-number");
        structure.ErrorType.ShouldBe(ErrorType.TypeMismatch);
        structure.ErrorMessage!.ShouldContain("invalid-json");
    }

    [Fact]
    public async Task ReturnsTheStructureDefaultWithTypeMismatchForAJsonConfigHoldingANumber()
    {
        var provider = await ReadyAsync(Bundles.Of(Bundles.Config("limits", "json", "\"42\"")));
        var defaultValue = new OpenFeatureValue(Structure.Empty);

        var details = await provider.ResolveStructureValueAsync("limits", defaultValue, null, Cancellation);

        details.Value.ShouldBeSameAs(defaultValue);
        details.Reason.ShouldBe(Reason.Error);
        details.ErrorType.ShouldBe(ErrorType.TypeMismatch);
        details.ErrorMessage!.ShouldContain("limits");
    }

    [Fact]
    public async Task ReturnsTheStructureDefaultWithTypeMismatchForAJsonConfigHoldingNull()
    {
        var provider = await ReadyAsync(Bundles.Of(Bundles.Config("limits", "json", "\"null\"")));
        var defaultValue = new OpenFeatureValue(Structure.Empty);

        var details = await provider.ResolveStructureValueAsync("limits", defaultValue, null, Cancellation);

        details.Value.ShouldBeSameAs(defaultValue);
        details.Reason.ShouldBe(Reason.Error);
        details.ErrorType.ShouldBe(ErrorType.TypeMismatch);
    }

    [Fact]
    public async Task ReturnsTheStructureDefaultWithTypeMismatchForAJsonConfigHoldingAList()
    {
        var provider = await ReadyAsync(Bundles.Of(Bundles.Config("limits", "json", "\"[1,2]\"")));
        var defaultValue = new OpenFeatureValue(Structure.Empty);

        var details = await provider.ResolveStructureValueAsync("limits", defaultValue, null, Cancellation);

        details.Value.ShouldBeSameAs(defaultValue);
        details.Reason.ShouldBe(Reason.Error);
        details.ErrorType.ShouldBe(ErrorType.TypeMismatch);
    }

    [Fact]
    public async Task ReturnsTheListDefaultWithTypeMismatchForAJsonConfigHoldingAnObject()
    {
        var provider = await ReadyAsync(Bundles.Of(Bundles.Config("tags", "json", "\"{\\\"a\\\":1}\"")));
        var defaultValue = new OpenFeatureValue(new List<OpenFeatureValue>());

        var details = await provider.ResolveStructureValueAsync("tags", defaultValue, null, Cancellation);

        details.Value.ShouldBeSameAs(defaultValue);
        details.Reason.ShouldBe(Reason.Error);
        details.ErrorType.ShouldBe(ErrorType.TypeMismatch);
    }

    [Fact]
    public async Task ReportsAJsonObjectReadWithAStructureDefaultAsAMatch()
    {
        var provider = await ReadyAsync(Bundles.Of(Bundles.Config("limits", "json", "\"{\\\"max\\\":3}\"")));

        var details = await provider.ResolveStructureValueAsync("limits", new OpenFeatureValue(Structure.Empty), null, Cancellation);

        details.Value.AsStructure!.TryGetValue("max", out var max).ShouldBeTrue();
        max!.AsInteger.ShouldBe(3);
        details.Reason.ShouldBe(Reason.TargetingMatch);
        details.ErrorType.ShouldBe(ErrorType.None);
    }

    [Fact]
    public async Task ReportsAJsonListReadWithAListDefaultAsAMatch()
    {
        var provider = await ReadyAsync(Bundles.Of(Bundles.Config("tags", "json", "\"[\\\"a\\\"]\"")));

        var details = await provider.ResolveStructureValueAsync("tags", new OpenFeatureValue(new List<OpenFeatureValue>()), null, Cancellation);

        details.Value.AsList.ShouldBe([new OpenFeatureValue("a")]);
        details.Reason.ShouldBe(Reason.TargetingMatch);
        details.ErrorType.ShouldBe(ErrorType.None);
    }

    [Fact]
    public async Task ResolvesAStructureFlagWithAScalarDefaultToTheJsonTheConfigHolds()
    {
        var provider = await ReadyAsync(Bundles.Of(Bundles.Config("limits", "json", "\"42\"")));

        var details = await provider.ResolveStructureValueAsync("limits", new OpenFeatureValue(0), null, Cancellation);

        details.Value.AsDouble.ShouldBe(42.0);
        details.Reason.ShouldBe(Reason.TargetingMatch);
    }

    [Fact]
    public async Task ReturnsTheSameStructureDefaultItWasGiven()
    {
        var provider = await ReadyAsync(Bundles.Of());
        var defaultValue = new OpenFeatureValue(Structure.Builder().Set("since", new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)).Build());

        var details = await provider.ResolveStructureValueAsync("missing-flag", defaultValue, null, Cancellation);

        details.Value.ShouldBeSameAs(defaultValue);
    }

    [Fact]
    public async Task ReportsTheStructureDefaultItWasGivenToTelemetryAsAJsonDocument()
    {
        var provider = await ReadyAsync(Bundles.Of());
        var threeRetries = new OpenFeatureValue(Structure.Builder().Set("retries", 3).Build());
        var fourRetries = new OpenFeatureValue(Structure.Builder().Set("retries", 4).Build());

        await provider.ResolveStructureValueAsync("missing-flag", threeRetries, null, Cancellation);
        await provider.ResolveStructureValueAsync("missing-flag", threeRetries, null, Cancellation);
        await provider.ResolveStructureValueAsync("other-flag", fourRetries, null, Cancellation);
        await provider.ShutdownAsync(Cancellation);

        var events = JsonDocument.Parse(await TelemetryBodyAsync()).RootElement
            .GetProperty("aggregatedEvents").GetProperty("evaluatedConfig").EnumerateArray()
            .Select(aggregated => aggregated.GetProperty("event"))
            .ToDictionary(evaluated => evaluated.GetProperty("key").GetString()!);
        var missing = events["missing-flag"];
        var other = events["other-flag"];
        missing.GetProperty("requestedType").GetString().ShouldBe("JsonElement");
        missing.GetProperty("usedDefault").GetBoolean().ShouldBeTrue();
        missing.GetProperty("defaultValue").TryGetProperty("value", out _).ShouldBeFalse();
        missing.GetProperty("defaultValue").GetProperty("valueId").GetString().ShouldNotBeNullOrEmpty();
        other.GetProperty("defaultValue").GetProperty("valueId").GetString()
            .ShouldNotBe(missing.GetProperty("defaultValue").GetProperty("valueId").GetString());
    }

    [Fact]
    public async Task MapsTheTargetingKeyNameAndTraitsOntoTheContextRulesAreEvaluatedAgainst()
    {
        var provider = await ReadyAsync(Bundles.Of(
            Bundles.Config("by-id", "string", "\"default\"", Bundles.Rule("identifier", null, "user-1", "matched")),
            Bundles.Config("by-name", "string", "\"default\"", Bundles.Rule("name", null, "Ada Lovelace", "matched")),
            Bundles.Config("by-trait", "string", "\"default\"", Bundles.Rule("traits", "/region", "EU", "matched"))));
        var matching = EvaluationContext.Builder()
            .SetTargetingKey("user-1")
            .Set("name", "Ada Lovelace")
            .Set("traits", Structure.Builder().Set("region", "EU").Build())
            .Build();
        var other = EvaluationContext.Builder().SetTargetingKey("user-2").Build();

        (await provider.ResolveStringValueAsync("by-id", "x", matching, Cancellation)).Value.ShouldBe("matched");
        (await provider.ResolveStringValueAsync("by-name", "x", matching, Cancellation)).Value.ShouldBe("matched");
        (await provider.ResolveStringValueAsync("by-trait", "x", matching, Cancellation)).Value.ShouldBe("matched");
        (await provider.ResolveStringValueAsync("by-id", "x", matching, Cancellation)).Variant.ShouldBe("rule-value");
        (await provider.ResolveStringValueAsync("by-id", "x", other, Cancellation)).Value.ShouldBe("default");
        (await provider.ResolveStringValueAsync("by-name", "x", other, Cancellation)).Value.ShouldBe("default");
        (await provider.ResolveStringValueAsync("by-trait", "x", other, Cancellation)).Value.ShouldBe("default");
    }

    [Fact]
    public async Task FallsBackToTheIdAttributeWhenThereIsNoTargetingKey()
    {
        var provider = await ReadyAsync(Bundles.Of(
            Bundles.Config("by-id", "string", "\"default\"", Bundles.Rule("identifier", null, "42", "matched"))));
        var withId = EvaluationContext.Builder().Set("id", 42).Build();
        var withBoth = EvaluationContext.Builder().SetTargetingKey("user-1").Set("id", 42).Build();

        (await provider.ResolveStringValueAsync("by-id", "x", withId, Cancellation)).Value.ShouldBe("matched");
        (await provider.ResolveStringValueAsync("by-id", "x", withBoth, Cancellation)).Value.ShouldBe("default");
    }

    [Fact]
    public async Task MapsATopLevelKindOntoTheContextRulesAreEvaluatedAgainst()
    {
        var provider = await ReadyAsync(Bundles.Of(
            Bundles.Config("by-kind", "string", "\"default\"", Bundles.Rule("kind", null, "device", "matched"))));
        var device = EvaluationContext.Builder().SetTargetingKey("42").Set("kind", "device").Build();
        var omitted = EvaluationContext.Builder().SetTargetingKey("42").Build();
        var inTraits = EvaluationContext.Builder()
            .SetTargetingKey("42")
            .Set("traits", Structure.Builder().Set("kind", "device").Build())
            .Build();

        (await provider.ResolveStringValueAsync("by-kind", "x", device, Cancellation)).Value.ShouldBe("matched");
        (await provider.ResolveStringValueAsync("by-kind", "x", omitted, Cancellation)).Value.ShouldBe("default");
        (await provider.ResolveStringValueAsync("by-kind", "x", inTraits, Cancellation)).Value.ShouldBe("default");
    }

    [Fact]
    public async Task ResolvesAContextWithAnInvalidKindSuccessfullyToTheValueForNoContext()
    {
        var provider = await ReadyAsync(Bundles.Of(
            Bundles.Config("by-id", "string", "\"default\"", Bundles.Rule("identifier", null, "user-1", "matched"))));
        var invalid = EvaluationContext.Builder().SetTargetingKey("user-1").Set("kind", "Device").Build();

        var details = await provider.ResolveStringValueAsync("by-id", "x", invalid, Cancellation);
        var withoutContext = await provider.ResolveStringValueAsync("by-id", "x", null, Cancellation);

        details.Value.ShouldBe("default");
        details.ErrorType.ShouldBe(ErrorType.None);
        details.ErrorMessage.ShouldBeNull();
        details.Reason.ShouldBe(withoutContext.Reason);
        details.Variant.ShouldBe(withoutContext.Variant);
    }

    [Fact]
    public async Task KeepsAnAnonymousContextOutOfTheReportedTelemetry()
    {
        var provider = await ReadyAsync(Bundles.Of(Bundles.Config("greeting", "string", "\"Bye\"")));
        var known = EvaluationContext.Builder().SetTargetingKey("known-user").Build();
        var hidden = EvaluationContext.Builder().SetTargetingKey("hidden-user").Set("anonymous", true).Build();

        await provider.ResolveStringValueAsync("greeting", "x", known, Cancellation);
        await provider.ResolveStringValueAsync("greeting", "x", hidden, Cancellation);
        await provider.ShutdownAsync(Cancellation);

        var telemetry = await TelemetryBodyAsync();
        telemetry.ShouldContain("known-user");
        telemetry.ShouldNotContain("hidden-user");
    }

    [Fact]
    public async Task IdentifiesItselfAsTheProviderWhenConnecting()
    {
        await ReadyAsync(Bundles.Of(Bundles.Config("greeting", "string", "\"Bye\"")));

        _server.UserAgents[0]!.ShouldMatch("^dotnet-openfeature-server-provider/\\S+$");
        _server.Bodies[0].ShouldContain("\"sdkName\":\"dotnet-openfeature-server-provider\"");
        _server.Bodies[0].ShouldMatch("\"sdkVersion\":\"[^\"]+\"");
    }

    [Fact]
    public async Task IdentifiesItselfAsTheProviderWhenReportingTelemetry()
    {
        var provider = await ReadyAsync(Bundles.Of(Bundles.Config("greeting", "string", "\"Bye\"")));

        await provider.ResolveStringValueAsync("greeting", "x", null, Cancellation);
        await provider.ShutdownAsync(Cancellation);

        (await TelemetryBodyAsync()).ShouldContain("\"sdkName\":\"dotnet-openfeature-server-provider\"");
        _server.UserAgents[_server.Paths.IndexOf("/server/telemetry/v1")]!.ShouldMatch("^dotnet-openfeature-server-provider/\\S+$");
    }

    [Fact]
    public async Task EmitsConfigurationChangedForTheFirstConfigStateAndForEveryUpdate()
    {
        var provider = await ReadyAsync(Bundles.Of(
            Bundles.Config("greeting", "string", "\"Bye\""),
            Bundles.Config("show-banner", "boolean", "true")));

        var initial = await NextEventAsync(provider);
        initial.Type.ShouldBe(ProviderEventTypes.ProviderConfigurationChanged);
        initial.ProviderName.ShouldBe("ConfigDirectorProvider");
        initial.FlagsChanged.ShouldBe(["greeting", "show-banner"]);

        _server.Push(Bundles.DeltaOf(Bundles.Config("greeting", "string", "\"Ciao\"")));

        var update = await NextEventAsync(provider);
        update.Type.ShouldBe(ProviderEventTypes.ProviderConfigurationChanged);
        update.FlagsChanged.ShouldBe(["greeting"]);
        (await provider.ResolveStringValueAsync("greeting", "Hello", null, Cancellation)).Value.ShouldBe("Ciao");
    }

    [Fact]
    public async Task EmitsConfigurationChangedWithRemovedFlagsAfterTheFlagsAnUpdateCarried()
    {
        var provider = await ReadyAsync(Bundles.Of(
            Bundles.Config("greeting", "string", "\"Bye\""),
            Bundles.Config("show-banner", "boolean", "true")));
        await NextEventAsync(provider);

        _server.Push(Bundles.Of(Bundles.Config("greeting", "string", "\"Ciao\"")));

        var update = await NextEventAsync(provider);
        update.Type.ShouldBe(ProviderEventTypes.ProviderConfigurationChanged);
        update.FlagsChanged.ShouldBe(["greeting", "show-banner"]);
        (await provider.ResolveBooleanValueAsync("show-banner", false, null, Cancellation)).Value.ShouldBeFalse();
    }

    [Fact]
    public async Task EmitsConfigurationChangedWithADependentFlagWhenAnUpdateCarriesOnlyItsPrerequisiteConfig()
    {
        var provider = await ReadyAsync(Bundles.Of(NewCheckoutForAna, ExpressPayRequiringNewCheckout));
        await NextEventAsync(provider);

        _server.Push(Bundles.DeltaOf(Bundles.Config("new-checkout", "boolean", "true")));

        var update = await NextEventAsync(provider);
        update.Type.ShouldBe(ProviderEventTypes.ProviderConfigurationChanged);
        update.FlagsChanged.ShouldBe(["express-pay", "new-checkout"]);
        (await provider.ResolveBooleanValueAsync("express-pay", false, WithTargetingKey("cleo"), Cancellation)).Value.ShouldBeTrue();
    }

    [Fact]
    public async Task ThrowsProviderNotReadyWhenNoConfigArrivesWithinTheTimeout()
    {
        _server.Replies(HttpStatusCode.BadGateway, "try again");
        var provider = Provider(TimeSpan.FromMilliseconds(200));

        var failure = await Should.ThrowAsync<ProviderNotReadyException>(provider.InitializeAsync(EvaluationContext.Empty, Cancellation));

        failure.ErrorType.ShouldBe(ErrorType.ProviderNotReady);
    }

    [Fact]
    public async Task ClosesTheClientWhenOpenFeatureShutsTheProviderDown()
    {
        var provider = await ReadyAsync(Bundles.Of(Bundles.Config("show-banner", "boolean", "true")));
        (await provider.ResolveBooleanValueAsync("show-banner", false, null, Cancellation)).Value.ShouldBeTrue();

        await provider.ShutdownAsync(Cancellation);

        var details = await provider.ResolveBooleanValueAsync("show-banner", false, null, Cancellation);
        details.Value.ShouldBeFalse();
        details.Reason.ShouldBe(Reason.Error);
        details.ErrorType.ShouldBe(ErrorType.ProviderFatal);
        details.ErrorMessage.ShouldBe("The ConfigDirector client has been closed.");
    }

    [Fact]
    public async Task ClosesTheClientWhenDisposed()
    {
        var provider = await ReadyAsync(Bundles.Of(Bundles.Config("show-banner", "boolean", "true")));

        provider.Dispose();

        (await provider.ResolveBooleanValueAsync("show-banner", false, null, Cancellation)).Value.ShouldBeFalse();
    }

    [Fact]
    public void NamesItselfInTheProviderMetadata() =>
        Provider().GetMetadata().Name.ShouldBe("ConfigDirectorProvider");

    [Fact]
    public void RejectsAMissingServerSdkKey()
    {
        Should.Throw<ArgumentNullException>(() => new ConfigDirectorProvider((string?)null));
        Should.Throw<ArgumentException>(() => new ConfigDirectorProvider(" "));
    }

    [Fact]
    public async Task ServesOfflineValuesWithoutAServerSdkKeyOrAConnection()
    {
        var provider = new ConfigDirectorProvider(new ConfigDirectorClientOptions
        {
            Connection =
            {
                Mode = ConnectionMode.Offline,
                Values = new Dictionary<string, object> { ["new-checkout"] = true },
                Url = _server.BaseUrl,
            },
        });
        _providers.Add(provider);
        await provider.InitializeAsync(EvaluationContext.Empty, Cancellation);

        var details = await provider.ResolveBooleanValueAsync("new-checkout", false, null, Cancellation);
        await provider.DisposeAsync();

        details.Value.ShouldBeTrue();
        details.Reason.ShouldBe(Reason.TargetingMatch);
        _server.Requests.ShouldBe(0);
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var provider in _providers)
        {
            await provider.DisposeAsync();
        }

        _server.Dispose();
    }

    private ConfigDirectorProvider Provider(TimeSpan? timeout = null)
    {
        var options = new ConfigDirectorClientOptions();
        if (timeout is { } chosen)
        {
            options.Connection.Timeout = chosen;
        }

        _server.Attach(options);
        var provider = new ConfigDirectorProvider("sdk-key", options);
        _providers.Add(provider);
        return provider;
    }

    private static EvaluationContext WithTargetingKey(string targetingKey) =>
        EvaluationContext.Builder().SetTargetingKey(targetingKey).Build();

    private async Task<ConfigDirectorProvider> ReadyAsync(string bundle)
    {
        _server.Bundle = bundle;
        var provider = Provider();
        await provider.InitializeAsync(EvaluationContext.Empty, Cancellation);
        return provider;
    }

    private static async Task<ProviderEventPayload> NextEventAsync(ConfigDirectorProvider provider)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        deadline.CancelAfter(Timeout);
        return (ProviderEventPayload)await provider.GetEventChannel().Reader.ReadAsync(deadline.Token);
    }

    private async Task<JsonElement> FirstReportedEvaluationAsync() =>
        JsonDocument.Parse(await TelemetryBodyAsync()).RootElement
            .GetProperty("aggregatedEvents").GetProperty("evaluatedConfig")[0].GetProperty("event");

    private async Task<string> TelemetryBodyAsync()
    {
        for (var attempt = 0; attempt < 500 && !_server.Paths.Contains("/server/telemetry/v1"); attempt++)
        {
            await Task.Delay(10, Cancellation);
        }

        var index = _server.Paths.IndexOf("/server/telemetry/v1");
        index.ShouldBeGreaterThanOrEqualTo(0, "no telemetry report arrived");
        return _server.Bodies[index];
    }
}
