using System.Text.Json;

namespace ConfigDirector.Tests.Integration;

public sealed class ClientPrerequisiteTests : IDisposable
{
    private const string NewCheckoutId = "11111111-1111-4111-8111-111111111111";
    private const string BetaTesters = "aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa";

    private const string BetaTestersByTrait = $$"""
        "{{BetaTesters}}": {"groups": [[{"id": "beta-testers-g0c0", "kind": "attribute", "attribute": "traits",
          "trait": "/betaTester", "operator": "is one of", "targetType": "text", "targetValues": ["true"]}]]}
        """;

    private const string BetaTestersByTeamPlan = $$"""
        "{{BetaTesters}}": {"groups": [[{"id": "beta-testers-g0c0", "kind": "attribute", "attribute": "traits",
          "trait": "/plan", "operator": "is one of", "targetType": "text", "targetValues": ["team"]}]]}
        """;

    private const string StorefrontSegments = BetaTestersByTrait + """
        , "bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb": {"groups": [[{"id": "internal-staff-g0c0", "kind": "attribute",
          "attribute": "traits", "trait": "/email", "operator": "ends with any of", "targetType": "text",
          "targetValues": ["@storefront.example"]}]]}
        """;

    private const string NewCheckout = $$$"""
        "new-checkout": {"id": "{{{NewCheckoutId}}}", "key": "new-checkout", "type": "boolean", "variations": [],
          "target": {"defaultValue": "false", "defaultValueId": "value-id-new-checkout-disabled", "rules": [
            {"id": "new-checkout-rule-1", "order": 0, "type": "conditional", "target": "value", "value": "true",
             "valueId": "value-id-new-checkout-enabled", "conditions": [{"id": "new-checkout-rule-1-condition",
             "kind": "segment", "operator": "in", "segmentId": "{{{BetaTesters}}}"}]},
            {"id": "new-checkout-rule-2", "order": 1, "type": "percentage", "target": "percentage", "percentages": [
              {"id": "new-checkout-rule-2-share", "percentage": 50, "value": "true", "valueId": "value-id-new-checkout-enabled"}]}]}}
        """;

    private const string NewCheckoutForEveryone = $$$"""
        "new-checkout": {"id": "{{{NewCheckoutId}}}", "key": "new-checkout", "type": "boolean", "variations": [],
          "target": {"defaultValue": "true", "defaultValueId": "value-id-new-checkout-enabled", "rules": []}}
        """;

    private const string NewCheckoutEnabled = $$"""
        {"configId": "{{NewCheckoutId}}", "operator": "is one of", "targetValues": ["true"]}
        """;

    private const string ExpressPay = $$$"""
        "express-pay": {"id": "22222222-2222-4222-8222-222222222222", "key": "express-pay", "type": "boolean", "variations": [],
          "target": {"defaultValue": "false", "defaultValueId": "value-id-express-pay-disabled",
            "prerequisites": [{{{NewCheckoutEnabled}}}],
            "prerequisitesNotMetValue": "false", "prerequisitesNotMetValueId": "value-id-express-pay-not-met", "rules": [
              {"id": "express-pay-rule-1", "order": 0, "type": "conditional", "target": "value", "value": "true",
               "valueId": "value-id-express-pay-enabled", "conditions": [{"id": "express-pay-rule-1-condition",
               "kind": "attribute", "attribute": "traits", "trait": "/plan", "operator": "is one of", "targetType": "text",
               "targetValues": ["team"]}]},
              {"id": "express-pay-rule-2", "order": 1, "type": "conditional", "target": "value", "value": "true",
               "valueId": "value-id-express-pay-enabled", "conditions": [{"id": "express-pay-rule-2-condition",
               "kind": "segment", "operator": "in", "segmentId": "bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb"}]}]}}
        """;

    private const string CheckoutCopy = $$$"""
        "checkout-cta-copy": {"id": "33333333-3333-4333-8333-333333333333", "key": "checkout-cta-copy", "type": "string",
          "variations": [{"id": "variation-control", "name": "control", "value": "Start free trial"},
                         {"id": "variation-treatment", "name": "treatment", "value": "Try it free"},
                         {"id": "variation-holdout", "name": "holdout", "value": "Check out"}],
          "target": {"defaultValue": "Start free trial", "defaultValueId": "value-id-control", "defaultVariationId": "variation-control",
            "prerequisites": [{{{NewCheckoutEnabled}}}],
            "prerequisitesNotMetValue": "Check out", "prerequisitesNotMetValueId": "value-id-holdout",
            "prerequisitesNotMetVariationId": "variation-holdout", "rules": [
              {"id": "rule-rollout", "order": 0, "type": "percentage", "target": "percentage", "percentages": [
                {"id": "share-treatment", "percentage": 100, "value": "Try it free", "valueId": "value-id-treatment",
                 "variationId": "variation-treatment"}]}]}}
        """;

    private const string DarkMode = """
        "dark-mode": {"id": "99999999-9999-4999-8999-999999999999", "key": "dark-mode", "type": "boolean", "variations": [],
          "target": {"defaultValue": "true", "defaultValueId": "value-id-on", "rules": []}}
        """;

    private static readonly Context Ana = new() { Id = "ana", Traits = { ["betaTester"] = true, ["plan"] = "team" } };
    private static readonly Context Ben = new() { Id = "ben", Traits = { ["plan"] = "free" } };
    private static readonly Context Cleo = new() { Id = "cleo", Traits = { ["plan"] = "team" } };
    private static readonly Context Dev = new() { Id = "dev", Traits = { ["email"] = "dev@storefront.example", ["plan"] = "free" } };

    private static readonly Variation Holdout = new() { Id = "variation-holdout", Name = "holdout" };

    private static readonly string Storefront = SetOf("full", [NewCheckout, ExpressPay], StorefrontSegments);

    private static readonly string Experiment = SetOf("full", [NewCheckout, CheckoutCopy], BetaTestersByTrait);

    private readonly SdkServer _server = new();

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task EvaluateServesAContextThatMeetsThePrerequisiteTheValueOfTheRuleItMatches()
    {
        await using var client = await ReadyClientAsync(Storefront);

        var evaluation = client.Evaluate("express-pay", false, Ana);

        evaluation.ShouldBe(new ConfigEvaluation
        {
            Key = "express-pay",
            Value = true,
            ValueId = "value-id-express-pay-enabled",
            IsDefault = false,
            Reason = EvaluationReason.FoundMatch,
            Context = Ana,
        });
    }

    [Fact]
    public async Task EvaluateServesAContextThatMeetsThePrerequisiteAndMatchesNoRuleTheDefaultTargetingRuleValue()
    {
        await using var client = await ReadyClientAsync(Storefront);

        var evaluation = client.Evaluate("express-pay", true, Ben);

        evaluation.ShouldBe(new ConfigEvaluation
        {
            Key = "express-pay",
            Value = false,
            ValueId = "value-id-express-pay-disabled",
            IsDefault = false,
            Reason = EvaluationReason.FoundMatch,
            Context = Ben,
        });
    }

    [Fact]
    public async Task EvaluateServesAContextThatFailsThePrerequisiteTheNotMetValue()
    {
        await using var client = await ReadyClientAsync(Storefront);

        var evaluation = client.Evaluate("express-pay", true, Cleo);

        evaluation.ShouldBe(new ConfigEvaluation
        {
            Key = "express-pay",
            Value = false,
            ValueId = "value-id-express-pay-not-met",
            IsDefault = false,
            Reason = EvaluationReason.PrerequisiteNotMet,
            Context = Cleo,
        });
    }

    [Fact]
    public async Task EvaluateServesAContextInASegmentOfTheConfigsOwnRulesThatFailsThePrerequisiteTheNotMetValue()
    {
        await using var client = await ReadyClientAsync(Storefront);

        var evaluation = client.Evaluate("express-pay", true, Dev);

        evaluation.ShouldBe(new ConfigEvaluation
        {
            Key = "express-pay",
            Value = false,
            ValueId = "value-id-express-pay-not-met",
            IsDefault = false,
            Reason = EvaluationReason.PrerequisiteNotMet,
            Context = Dev,
        });
    }

    [Fact]
    public async Task GetValueReturnsTheNotMetValueToAContextThatFailsThePrerequisite()
    {
        await using var client = await ReadyClientAsync(Storefront);

        var enabled = client.GetValue("express-pay", true, Cleo);

        enabled.ShouldBeFalse();
    }

    [Fact]
    public async Task GetValueReturnsTheValueTheTargetingRulesServeToAContextThatMeetsThePrerequisite()
    {
        await using var client = await ReadyClientAsync(Storefront);

        var enabled = client.GetValue("express-pay", false, Ana);

        enabled.ShouldBeTrue();
    }

    [Fact]
    public async Task EvaluateReturnsTheNotMetValuesVariation()
    {
        await using var client = await ReadyClientAsync(Experiment);

        var evaluation = client.Evaluate("checkout-cta-copy", "in-code", Cleo);

        evaluation.ShouldBe(new ConfigEvaluation
        {
            Key = "checkout-cta-copy",
            Value = "Check out",
            ValueId = "value-id-holdout",
            Variation = Holdout,
            IsDefault = false,
            Reason = EvaluationReason.PrerequisiteNotMet,
            Context = Cleo,
        });
    }

    [Fact]
    public async Task EvaluateServesTheNotMetValueWhenThePayloadDoesNotHoldThePrerequisiteConfig()
    {
        await using var client = await ReadyClientAsync(SetOf("full", [ExpressPay], StorefrontSegments));

        var evaluation = client.Evaluate("express-pay", true, Ana);

        evaluation.Value.ShouldBe(false);
        evaluation.ValueId.ShouldBe("value-id-express-pay-not-met");
        evaluation.IsDefault.ShouldBeFalse();
        evaluation.Reason.ShouldBe(EvaluationReason.PrerequisiteNotMet);
    }

    [Fact]
    public async Task EvaluateMeetsThePrerequisitesOfAChainOfFiveConfigs()
    {
        await using var client = await ReadyClientAsync(SetOf(
            "full",
            [ChainRequiring(1, 2), ChainRequiring(2, 3), ChainRequiring(3, 4), ChainRequiring(4, 5), ChainServing(5, "open")]));

        var evaluation = client.Evaluate("chain-1", "in-code", Cleo);

        evaluation.Value.ShouldBe("open");
        evaluation.ValueId.ShouldBe("value-id-open");
        evaluation.Reason.ShouldBe(EvaluationReason.FoundMatch);
    }

    [Fact]
    public async Task EvaluateServesTheNotMetValueWhenAPrerequisiteWouldEvaluateTheSixthConfigOfAChain()
    {
        await using var client = await ReadyClientAsync(SetOf(
            "full",
            [
                ChainRequiring(1, 2),
                ChainRequiring(2, 3),
                ChainRequiring(3, 4),
                ChainRequiring(4, 5),
                ChainRequiring(5, 6),
                ChainServing(6, "open"),
            ]));

        var evaluation = client.Evaluate("chain-1", "in-code", Cleo);

        evaluation.Value.ShouldBe("closed");
        evaluation.ValueId.ShouldBe("value-id-closed");
        evaluation.IsDefault.ShouldBeFalse();
        evaluation.Reason.ShouldBe(EvaluationReason.PrerequisiteNotMet);
    }

    [Fact]
    public async Task EvaluateReturnsTheInCodeDefaultValueWhenTheNotMetValueCannotBeRead()
    {
        await using var client = await ReadyClientAsync(Storefront);

        var evaluation = client.Evaluate("express-pay", 7, Cleo);

        evaluation.ShouldBe(new ConfigEvaluation
        {
            Key = "express-pay",
            Value = 7,
            IsDefault = true,
            Reason = EvaluationReason.InvalidNumber,
            Context = Cleo,
        });
    }

    [Fact]
    public async Task ConfigEvaluatedIsRaisedOnceForTheConfigThatWasReadAndNotForThePrerequisiteConfig()
    {
        await using var client = await ReadyClientAsync(Storefront);
        var raised = new List<ConfigEvaluation>();
        client.ConfigEvaluated += (_, evaluated) => raised.Add(evaluated.Evaluation);

        client.GetValue("express-pay", true, Cleo);

        raised.ShouldHaveSingleItem().ShouldBe(new ConfigEvaluation
        {
            Key = "express-pay",
            Value = false,
            ValueId = "value-id-express-pay-not-met",
            IsDefault = false,
            Reason = EvaluationReason.PrerequisiteNotMet,
            Context = Cleo,
        });
    }

    [Fact]
    public async Task ReportsOneEvaluationOfTheConfigThatWasReadAndNoneOfThePrerequisiteConfig()
    {
        await using var client = await ReadyClientAsync(Storefront);

        client.GetValue("express-pay", true, Cleo);
        await client.DisposeAsync();

        var evaluation = (await ReportedEvaluationsAsync()).ShouldHaveSingleItem();
        evaluation.GetProperty("count").GetInt32().ShouldBe(1);
        var evaluated = evaluation.GetProperty("event");
        evaluated.GetProperty("key").GetString().ShouldBe("express-pay");
        evaluated.GetProperty("contextId").GetString().ShouldBe("cleo");
        evaluated.GetProperty("evaluatedValue").GetProperty("value").GetString().ShouldBe("false");
        evaluated.GetProperty("evaluatedValueId").GetString().ShouldBe("value-id-express-pay-not-met");
        evaluated.GetProperty("usedDefault").GetBoolean().ShouldBeFalse();
        evaluated.GetProperty("evaluationReason").GetString().ShouldBe("prerequisite-not-met");
        evaluated.TryGetProperty("ruleId", out _).ShouldBeFalse();
        evaluated.TryGetProperty("shareId", out _).ShouldBeFalse();
    }

    [Fact]
    public async Task ReportsTheNotMetValuesVariationAndNoRuleOrShareOfARolloutTheContextNeverReached()
    {
        await using var client = await ReadyClientAsync(Experiment);

        client.GetValue("checkout-cta-copy", "in-code", Cleo);
        await client.DisposeAsync();

        var evaluated = (await ReportedEvaluationsAsync()).ShouldHaveSingleItem().GetProperty("event");
        evaluated.GetProperty("key").GetString().ShouldBe("checkout-cta-copy");
        evaluated.GetProperty("evaluatedValue").GetProperty("value").GetString().ShouldBe("Check out");
        evaluated.GetProperty("evaluationReason").GetString().ShouldBe("prerequisite-not-met");
        evaluated.GetProperty("variationId").GetString().ShouldBe("variation-holdout");
        evaluated.TryGetProperty("ruleId", out _).ShouldBeFalse();
        evaluated.TryGetProperty("shareId", out _).ShouldBeFalse();
    }

    [Fact]
    public async Task ReportsTheRuleShareAndVariationOfTheRolloutThatServedAContextWhoMeetsThePrerequisite()
    {
        await using var client = await ReadyClientAsync(Experiment);

        client.GetValue("checkout-cta-copy", "in-code", Ana);
        await client.DisposeAsync();

        var evaluated = (await ReportedEvaluationsAsync()).ShouldHaveSingleItem().GetProperty("event");
        evaluated.GetProperty("key").GetString().ShouldBe("checkout-cta-copy");
        evaluated.GetProperty("evaluatedValue").GetProperty("value").GetString().ShouldBe("Try it free");
        evaluated.GetProperty("evaluationReason").GetString().ShouldBe("found-match");
        evaluated.GetProperty("ruleId").GetString().ShouldBe("rule-rollout");
        evaluated.GetProperty("shareId").GetString().ShouldBe("share-treatment");
        evaluated.GetProperty("variationId").GetString().ShouldBe("variation-treatment");
    }

    [Fact]
    public async Task GetAllConfigsReturnsTheNotMetValueToAContextThatFailsThePrerequisite()
    {
        await using var client = await ReadyClientAsync(Storefront);

        var states = client.GetAllConfigs(Cleo);

        states.Keys.ShouldBe(["new-checkout", "express-pay"], ignoreOrder: true);
        states["new-checkout"].Value.ShouldBe("false");
        states["new-checkout"].ValueId.ShouldBe("value-id-new-checkout-disabled");
        states["express-pay"].Value.ShouldBe("false");
        states["express-pay"].ValueId.ShouldBe("value-id-express-pay-not-met");
    }

    [Fact]
    public async Task GetAllConfigsReturnsTheNotMetValuesVariationAndNoRuleOrShare()
    {
        await using var client = await ReadyClientAsync(Experiment);

        var state = client.GetAllConfigs(Cleo)["checkout-cta-copy"];

        state.Value.ShouldBe("Check out");
        state.ValueId.ShouldBe("value-id-holdout");
        state.Variation.ShouldBe(Holdout);
        state.RuleId.ShouldBeNull();
        state.ShareId.ShouldBeNull();
    }

    [Fact]
    public async Task GetAllConfigsChecksAPrerequisiteConfigThatTheRequestedKeysLeaveOut()
    {
        await using var client = await ReadyClientAsync(Storefront);

        var states = client.GetAllConfigs(Ana, ["express-pay"]);

        states.Keys.ShouldBe(["express-pay"]);
        states["express-pay"].Value.ShouldBe("true");
        states["express-pay"].ValueId.ShouldBe("value-id-express-pay-enabled");
    }

    [Fact]
    public async Task CallsTheWatchesOfADependentConfigWhenADeltaCarriesOnlyItsPrerequisiteConfig()
    {
        _server.Bundle = SetOf("full", [NewCheckout, ExpressPay, DarkMode], StorefrontSegments);
        await using var client = Client();
        var updates = UpdatesOf(client);
        var expressPayValues = new List<bool>();
        var darkModeValues = new List<bool>();
        client.Watch("express-pay", false, expressPayValues.Add, Cleo);
        client.Watch("dark-mode", false, darkModeValues.Add, Cleo);
        await client.InitializeAsync(Cancellation);

        _server.Push(SetOf("delta", [NewCheckoutForEveryone]));
        await WaitAsync(() => updates.Count == 2 && expressPayValues.Count == 2);

        updates[1].Keys.ShouldBe(["express-pay", "new-checkout"]);
        updates[1].RemovedKeys.ShouldBeEmpty();
        expressPayValues.ShouldBe([false, true]);
        darkModeValues.ShouldBe([true]);
    }

    [Fact]
    public async Task CallsTheWatchesOfEveryConfigThatDependsOnTheCarriedConfigThroughAChain()
    {
        _server.Bundle = SetOf("full", [ChainRequiring(1, 2), ChainRequiring(2, 3), ChainServing(3, "open")]);
        await using var client = Client();
        var updates = UpdatesOf(client);
        var firstConfigValues = new List<string>();
        var secondConfigValues = new List<string>();
        client.Watch("chain-1", "in-code", firstConfigValues.Add);
        client.Watch("chain-2", "in-code", secondConfigValues.Add);
        await client.InitializeAsync(Cancellation);

        _server.Push(SetOf("delta", [ChainServing(3, "shut")]));
        await WaitAsync(() => updates.Count == 2 && firstConfigValues.Count == 2 && secondConfigValues.Count == 2);

        updates[1].Keys.ShouldBe(["chain-1", "chain-2", "chain-3"]);
        firstConfigValues.ShouldBe(["open", "closed"]);
        secondConfigValues.ShouldBe(["open", "closed"]);
    }

    [Fact]
    public async Task CallsTheWatchesOfADependentConfigWhenADeltaCarriesOnlyASegmentItsPrerequisiteConfigsRulesUse()
    {
        _server.Bundle = Storefront;
        await using var client = Client();
        var updates = UpdatesOf(client);
        var expressPayValues = new List<bool>();
        client.Watch("express-pay", false, expressPayValues.Add, Cleo);
        await client.InitializeAsync(Cancellation);

        _server.Push(SetOf("delta", [], BetaTestersByTeamPlan));
        await WaitAsync(() => updates.Count == 2 && expressPayValues.Count == 2);

        updates[1].Keys.ShouldBe(["express-pay", "new-checkout"]);
        expressPayValues.ShouldBe([false, true]);
    }

    [Fact]
    public async Task CallsTheWatchesOfAConfigWhoseSecondPrerequisiteIsOnTheCarriedConfig()
    {
        _server.Bundle = SetOf("full", [ChainRequiring(1, 2, 3), ChainServing(2, "open"), ChainServing(3, "open")]);
        await using var client = Client();
        var updates = UpdatesOf(client);
        var dependentConfigValues = new List<string>();
        client.Watch("chain-1", "in-code", dependentConfigValues.Add);
        await client.InitializeAsync(Cancellation);

        _server.Push(SetOf("delta", [ChainServing(3, "shut")]));
        await WaitAsync(() => updates.Count == 2 && dependentConfigValues.Count == 2);

        updates[1].Keys.ShouldBe(["chain-1", "chain-3"]);
        dependentConfigValues.ShouldBe(["open", "closed"]);
    }

    [Fact]
    public async Task KeepsCheckingAPrerequisiteConfigFromAnEarlierPayloadAfterADeltaThatDoesNotCarryIt()
    {
        _server.Bundle = Storefront;
        await using var client = Client();
        var updates = UpdatesOf(client);
        await client.InitializeAsync(Cancellation);
        _server.Push(SetOf("delta", [DarkMode]));
        await WaitAsync(() => updates.Count == 2);

        var evaluation = client.Evaluate("express-pay", false, Ana);

        updates[1].Keys.ShouldBe(["dark-mode"]);
        evaluation.Value.ShouldBe(true);
        evaluation.ValueId.ShouldBe("value-id-express-pay-enabled");
        evaluation.Reason.ShouldBe(EvaluationReason.FoundMatch);
    }

    [Fact]
    public async Task ServesTheNotMetValueOnceAFullUpdateNoLongerCarriesThePrerequisiteConfig()
    {
        _server.Bundle = Storefront;
        await using var client = Client();
        var updates = UpdatesOf(client);
        await client.InitializeAsync(Cancellation);
        _server.Push(SetOf("full", [ExpressPay], StorefrontSegments));
        await WaitAsync(() => updates.Count == 2);

        var evaluation = client.Evaluate("express-pay", true, Ana);

        updates[1].RemovedKeys.ShouldBe(["new-checkout"]);
        evaluation.Value.ShouldBe(false);
        evaluation.Reason.ShouldBe(EvaluationReason.PrerequisiteNotMet);
    }

    [Fact]
    public async Task ListsADependentConfigOnceWhenADeltaCarriesItTogetherWithItsPrerequisiteConfig()
    {
        _server.Bundle = Storefront;
        await using var client = Client();
        var updates = UpdatesOf(client);
        var expressPayValues = new List<bool>();
        client.Watch("express-pay", false, expressPayValues.Add, Cleo);
        await client.InitializeAsync(Cancellation);

        _server.Push(SetOf("delta", [NewCheckoutForEveryone, ExpressPay]));
        await WaitAsync(() => updates.Count == 2 && expressPayValues.Count == 2);

        updates[1].Keys.ShouldBe(["express-pay", "new-checkout"]);
        expressPayValues.ShouldBe([false, true]);
    }

    [Fact]
    public async Task ListsEachOfTwoConfigsThatAreEachOthersPrerequisiteOnce()
    {
        _server.Bundle = SetOf("full", [ChainRequiring(1, 2), ChainRequiring(2, 1)]);
        await using var client = Client();
        var updates = UpdatesOf(client);
        await client.InitializeAsync(Cancellation);

        _server.Push(SetOf("delta", [ChainRequiring(1, 2)]));
        await WaitAsync(() => updates.Count == 2);

        updates[1].Keys.ShouldBe(["chain-1", "chain-2"]);
    }

    [Fact]
    public async Task ChecksAPrerequisiteOnARenamedConfigAgainstTheDeltaThatCarriedOnlyItsCurrentKey()
    {
        _server.Bundle = SetOf("full", [ChainRequiring(1, 2), ChainServing(2, "shut"), ChainUnderItsOldKey(2, "shut")]);
        await using var client = Client();
        var updates = UpdatesOf(client);
        await client.InitializeAsync(Cancellation);

        _server.Push(SetOf("delta", [ChainServing(2, "open")]));
        await WaitAsync(() => updates.Count == 2);

        client.GetValue("chain-2", "in-code").ShouldBe("open");
        client.GetValue("chain-1", "in-code").ShouldBe("open");
    }

    [Fact]
    public async Task KeepsCheckingARenamedPrerequisiteConfigsNewestDefinitionAfterADeltaOfAnotherConfig()
    {
        _server.Bundle = SetOf("full", [ChainRequiring(1, 2), ChainServing(2, "shut"), ChainUnderItsOldKey(2, "shut")]);
        await using var client = Client();
        var updates = UpdatesOf(client);
        await client.InitializeAsync(Cancellation);

        _server.Push(SetOf("delta", [ChainServing(2, "open")]));
        await WaitAsync(() => updates.Count == 2);
        _server.Push(SetOf("delta", [ChainServing(3, "open")]));
        await WaitAsync(() => updates.Count == 3);

        client.GetValue("chain-1", "in-code").ShouldBe("open");
    }

    [Fact]
    public async Task KeepsServingTheOldKeyOfARenamedConfigAfterADeltaThatCarriesOnlyItsNewKey()
    {
        _server.Bundle = SetOf("full", [ChainUnderItsOldKey(2, "open")]);
        await using var client = Client();
        var updates = UpdatesOf(client);
        await client.InitializeAsync(Cancellation);

        _server.Push(SetOf("delta", [ChainServing(2, "open")]));
        await WaitAsync(() => updates.Count == 2);

        client.GetValue("chain-2", "in-code").ShouldBe("open");
        client.GetValue("old-chain-2", "in-code").ShouldBe("open");
    }

    [Fact]
    public async Task StopsMeetingAPrerequisiteOnceItsConfigsKeyBelongsToAConfigWithAnotherId()
    {
        _server.Bundle = SetOf("full", [ChainRequiring(1, 2), ChainServing(2, "open")]);
        await using var client = Client();
        var updates = UpdatesOf(client);
        await client.InitializeAsync(Cancellation);

        _server.Push(SetOf("delta", [ChainServing(2, "open").Replace(ChainConfigId(2), ChainConfigId(3), StringComparison.Ordinal)]));
        await WaitAsync(() => updates.Count == 2);

        client.GetValue("chain-2", "in-code").ShouldBe("open");
        client.GetValue("chain-1", "in-code").ShouldBe("closed");
    }

    [Fact]
    public async Task CallsTheWatchesOfADependentConfigWhenItsPrerequisiteConfigsKeyGoesToAConfigWithAnotherId()
    {
        _server.Bundle = SetOf("full", [ChainRequiring(1, 2), ChainServing(2, "open")]);
        await using var client = Client();
        var updates = UpdatesOf(client);
        var dependentConfigValues = new List<string>();
        client.Watch("chain-1", "in-code", dependentConfigValues.Add);
        await client.InitializeAsync(Cancellation);

        _server.Push(SetOf("delta", [ChainServing(2, "open").Replace(ChainConfigId(2), ChainConfigId(3), StringComparison.Ordinal)]));
        await WaitAsync(() => updates.Count == 2);

        updates[1].Keys.ShouldBe(["chain-1", "chain-2"]);
        updates[1].RemovedKeys.ShouldBeEmpty();
        await WaitAsync(() => dependentConfigValues.Count == 2);
        dependentConfigValues.ShouldBe(["open", "closed"]);
    }

    public void Dispose() => _server.Dispose();

    private static string ChainConfigId(int position) => $"c{position}000000-0000-4000-8000-000000000000";

    private static string ChainServing(int position, string defaultValue) =>
        $$$"""
        "chain-{{{position}}}": {"id": "{{{ChainConfigId(position)}}}", "key": "chain-{{{position}}}", "type": "string", "variations": [],
          "target": {"defaultValue": "{{{defaultValue}}}", "defaultValueId": "value-id-{{{defaultValue}}}", "rules": []}}
        """;

    private static string ChainUnderItsOldKey(int position, string defaultValue) =>
        ChainServing(position, defaultValue).Replace($"\"chain-{position}\"", $"\"old-chain-{position}\"", StringComparison.Ordinal);

    private static string ChainRequiring(int position, params int[] prerequisiteConfigPositions)
    {
        var prerequisites = prerequisiteConfigPositions.Select(prerequisiteConfigPosition =>
            $$"""{"configId": "{{ChainConfigId(prerequisiteConfigPosition)}}", "operator": "is one of", "targetValues": ["open"]}""");
        return $$$"""
            "chain-{{{position}}}": {"id": "{{{ChainConfigId(position)}}}", "key": "chain-{{{position}}}", "type": "string", "variations": [],
              "target": {"defaultValue": "open", "defaultValueId": "value-id-open",
                "prerequisites": [{{{string.Join(", ", prerequisites)}}}],
                "prerequisitesNotMetValue": "closed", "prerequisitesNotMetValueId": "value-id-closed", "rules": []}}
            """;
    }

    private static string SetOf(string kind, string[] configs, string segments = "") =>
        $$$$"""
        {"kind": "{{{{kind}}}}", "timestamp": "2026-08-01T12:00:00.000Z",
         "configs": { {{{{string.Join(", ", configs)}}}} }, "segments": { {{{{segments}}}} }}
        """;

    private static List<ConfigsUpdatedEventArgs> UpdatesOf(ConfigDirectorClient client)
    {
        var updates = new List<ConfigsUpdatedEventArgs>();
        client.ConfigsUpdated += (_, updated) => updates.Add(updated);
        return updates;
    }

    private ConfigDirectorClient Client()
    {
        var options = new ConfigDirectorClientOptions();
        _server.Attach(options);
        return new ConfigDirectorClient("server-sdk-key", options);
    }

    private async Task<ConfigDirectorClient> ReadyClientAsync(string bundle)
    {
        _server.Bundle = bundle;
        var client = Client();
        await client.InitializeAsync(Cancellation);
        return client;
    }

    private async Task<JsonElement[]> ReportedEvaluationsAsync()
    {
        await WaitAsync(() => _server.Paths.Contains("/server/telemetry/v1"));
        var report = JsonDocument.Parse(_server.Bodies[_server.Paths.IndexOf("/server/telemetry/v1")]).RootElement;
        return [.. report.GetProperty("aggregatedEvents").GetProperty("evaluatedConfig").EnumerateArray()];
    }

    private static async Task WaitAsync(Func<bool> until)
    {
        for (var attempt = 0; attempt < 300 && !until(); attempt++)
        {
            await Task.Delay(10, Cancellation);
        }

        until().ShouldBeTrue();
    }
}
