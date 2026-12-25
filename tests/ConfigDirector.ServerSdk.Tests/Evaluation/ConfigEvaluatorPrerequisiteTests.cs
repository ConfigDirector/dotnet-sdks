using ConfigDirector.Evaluation;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace ConfigDirector.Tests.Evaluation;

public class ConfigEvaluatorPrerequisiteTests
{
    private const string BetaTesters = "aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa";
    private const string InternalStaff = "bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb";
    private const string NewCheckoutId = "11111111-1111-4111-8111-111111111111";
    private const string ExpressPayId = "22222222-2222-4222-8222-222222222222";
    private const string GateId = "33333333-3333-4333-8333-333333333333";
    private const string SecondGateId = "44444444-4444-4444-8444-444444444444";
    private const string DependentId = "55555555-5555-4555-8555-555555555555";

    private static readonly Context Ana = new() { Id = "ana", Traits = { ["betaTester"] = true, ["plan"] = "team" } };
    private static readonly Context Ben = new() { Id = "ben", Traits = { ["plan"] = "free" } };
    private static readonly Context Cleo = new() { Id = "cleo", Traits = { ["plan"] = "team" } };
    private static readonly Context Dev = new() { Id = "dev", Traits = { ["email"] = "dev@storefront.example", ["plan"] = "free" } };
    private static readonly Context User = new() { Id = "u1" };

    private static readonly IReadOnlyDictionary<string, Segment> StorefrontSegments =
        new Dictionary<string, Segment>(StringComparer.Ordinal)
        {
            [BetaTesters] = new Segment { Groups = [[TraitCondition("/betaTester", "is one of", "true")]] },
            [InternalStaff] = new Segment { Groups = [[TraitCondition("/email", "ends with any of", "@storefront.example")]] },
        };

    private static readonly Config NewCheckout = new()
    {
        Id = NewCheckoutId,
        Key = "new-checkout",
        Type = ConfigType.Boolean,
        Target = new TargetingRules
        {
            DefaultValue = "false",
            DefaultValueId = "id-of-false",
            Rules =
            [
                new ConditionalRule
                {
                    Id = "new-checkout-r0",
                    Order = 0,
                    Value = "true",
                    ValueId = "id-of-true",
                    Conditions = [new SegmentCondition { Id = "new-checkout-r0c0", Operator = "in", SegmentId = BetaTesters }],
                },
                new PercentageRule
                {
                    Id = "new-checkout-r1",
                    Order = 1,
                    Percentages = [new PercentageBucket { Id = "new-checkout-r1s0", Percentage = 50, Value = "true", ValueId = "id-of-true" }],
                },
            ],
        },
    };

    private static readonly Config ExpressPay = new()
    {
        Id = ExpressPayId,
        Key = "express-pay",
        Type = ConfigType.Boolean,
        Target = new TargetingRules
        {
            DefaultValue = "false",
            DefaultValueId = "id-of-false",
            Prerequisites = [PrerequisiteOn(NewCheckoutId, "is one of", "true")],
            PrerequisitesNotMetValue = "false",
            PrerequisitesNotMetValueId = "id-of-not-met-false",
            Rules =
            [
                new ConditionalRule
                {
                    Id = "express-pay-r0",
                    Order = 0,
                    Value = "true",
                    ValueId = "id-of-true",
                    Conditions = [TraitCondition("/plan", "is one of", "team")],
                },
                new ConditionalRule
                {
                    Id = "express-pay-r1",
                    Order = 1,
                    Value = "true",
                    ValueId = "id-of-true",
                    Conditions = [new SegmentCondition { Id = "express-pay-r1c0", Operator = "in", SegmentId = InternalStaff }],
                },
            ],
        },
    };

    [Fact]
    public void ServesTheNotMetValueWithItsValueIdToAContextThatFailsThePrerequisite()
    {
        var served = EvaluateInTheStorefront(ExpressPay, Cleo);

        served.State.ShouldBe(new ConfigState
        {
            Id = ExpressPayId,
            Key = "express-pay",
            Type = ConfigType.Boolean,
            Value = "false",
            ValueId = "id-of-not-met-false",
        });
        served.Reason.ShouldBe(EvaluationReason.PrerequisiteNotMet);
    }

    [Fact]
    public void ServesTheNotMetValueToAContextInASegmentOfTheConfigsOwnRulesThatFailsThePrerequisite()
    {
        var served = EvaluateInTheStorefront(ExpressPay, Dev);

        served.State.Value.ShouldBe("false");
        served.State.ValueId.ShouldBe("id-of-not-met-false");
        served.Reason.ShouldBe(EvaluationReason.PrerequisiteNotMet);
    }

    [Fact]
    public void ServesTheRuleThatMatchesToAContextThatMeetsThePrerequisite()
    {
        var served = EvaluateInTheStorefront(ExpressPay, Ana);

        served.State.Value.ShouldBe("true");
        served.State.ValueId.ShouldBe("id-of-true");
        served.Reason.ShouldBe(EvaluationReason.FoundMatch);
    }

    [Fact]
    public void ServesTheDefaultTargetingRuleValueToAContextThatMeetsThePrerequisiteAndMatchesNoRule()
    {
        var served = EvaluateInTheStorefront(ExpressPay, Ben);

        served.State.Value.ShouldBe("false");
        served.State.ValueId.ShouldBe("id-of-false");
        served.Reason.ShouldBe(EvaluationReason.FoundMatch);
    }

    [Fact]
    public void EvaluatesAConfigWithoutPrerequisitesByItsRules()
    {
        var served = EvaluateInTheStorefront(NewCheckout, Cleo);

        served.State.Value.ShouldBe("false");
        served.State.ValueId.ShouldBe("id-of-false");
        served.Reason.ShouldBe(EvaluationReason.FoundMatch);
    }

    [Fact]
    public void ServesTheNotMetValuesVariationAndNoRuleOrShareOfTheConfigsOwnRollout()
    {
        var experiment = new Config
        {
            Id = "77777777-7777-4777-8777-777777777777",
            Key = "checkout-experiment",
            Type = ConfigType.String,
            Variations =
            [
                new Variation { Id = "variation-control", Name = "Control" },
                new Variation { Id = "variation-treatment", Name = "Treatment" },
            ],
            Target = new TargetingRules
            {
                DefaultValue = "treatment",
                DefaultValueId = "id-of-treatment",
                DefaultVariationId = "variation-treatment",
                Prerequisites = [PrerequisiteOn(GateId, "is one of", "true")],
                PrerequisitesNotMetValue = "control",
                PrerequisitesNotMetValueId = "id-of-control",
                PrerequisitesNotMetVariationId = "variation-control",
                Rules =
                [
                    new PercentageRule
                    {
                        Id = "checkout-experiment-r0",
                        Order = 0,
                        Percentages =
                        [
                            new PercentageBucket
                            {
                                Id = "checkout-experiment-r0s0",
                                Percentage = 100,
                                Value = "treatment",
                                ValueId = "id-of-treatment",
                                VariationId = "variation-treatment",
                            },
                        ],
                    },
                ],
            },
        };

        var served = Evaluate(experiment, FlagServing(GateId, "gate", "false"));

        served.State.Value.ShouldBe("control");
        served.State.ValueId.ShouldBe("id-of-control");
        served.State.Variation.ShouldBe(new Variation { Id = "variation-control", Name = "Control" });
        served.State.RuleId.ShouldBeNull();
        served.State.ShareId.ShouldBeNull();
    }

    [Fact]
    public void RunsTheRulesOfAConfigWhosePrerequisitesListIsEmpty()
    {
        var served = Evaluate(DependentOn());

        served.State.Value.ShouldBe("default");
        served.Reason.ShouldBe(EvaluationReason.FoundMatch);
    }

    [Fact]
    public void MeetsIsNotOneOfWhenThePrerequisiteConfigServesAValueOutsideTheList()
    {
        var served = Evaluate(DependentOn(PrerequisiteOn(GateId, "is NOT one of", "true")), FlagServing(GateId, "gate", "false"));

        served.State.Value.ShouldBe("default");
        served.Reason.ShouldBe(EvaluationReason.FoundMatch);
    }

    [Fact]
    public void DoesNotMeetIsNotOneOfWhenThePrerequisiteConfigServesAListedValue()
    {
        var served = Evaluate(DependentOn(PrerequisiteOn(GateId, "is NOT one of", "true")), FlagServing(GateId, "gate", "true"));

        served.State.Value.ShouldBe("not-met");
        served.Reason.ShouldBe(EvaluationReason.PrerequisiteNotMet);
    }

    [Fact]
    public void MatchesTheOperatorWithoutRegardToCase()
    {
        var served = Evaluate(DependentOn(PrerequisiteOn(GateId, "IS not ONE of", "true")), FlagServing(GateId, "gate", "false"));

        served.State.Value.ShouldBe("default");
    }

    [Fact]
    public void DoesNotMeetAPrerequisiteWhoseOperatorItDoesNotKnow()
    {
        var served = Evaluate(DependentOn(PrerequisiteOn(GateId, "equals", "true")), FlagServing(GateId, "gate", "true"));

        served.State.Value.ShouldBe("not-met");
        served.Reason.ShouldBe(EvaluationReason.PrerequisiteNotMet);
    }

    [Fact]
    public void ComparesTheServedValueByExactText()
    {
        var plan = FlagServing(GateId, "plan", "Pro") with { Type = ConfigType.String };

        var served = Evaluate(DependentOn(PrerequisiteOn(GateId, "is one of", "pro", " Pro")), plan);

        served.State.Value.ShouldBe("not-met");
    }

    [Fact]
    public void ComparesANumberAsTextRatherThanByItsAmount()
    {
        var limit = FlagServing(GateId, "limit", "10") with { Type = ConfigType.Integer };

        var served = Evaluate(DependentOn(PrerequisiteOn(GateId, "is one of", "10.0")), limit);

        served.State.Value.ShouldBe("not-met");
    }

    [Fact]
    public void DoesNotMeetIsOneOfWhenThePrerequisiteConfigIsNotAmongTheConfigsGiven()
    {
        var served = Evaluate(DependentOn(PrerequisiteOn(GateId, "is one of", "true")));

        served.State.Value.ShouldBe("not-met");
        served.Reason.ShouldBe(EvaluationReason.PrerequisiteNotMet);
    }

    [Fact]
    public void DoesNotMeetIsNotOneOfWhenThePrerequisiteConfigIsNotAmongTheConfigsGiven()
    {
        var served = Evaluate(DependentOn(PrerequisiteOn(GateId, "is NOT one of", "true")));

        served.State.Value.ShouldBe("not-met");
        served.Reason.ShouldBe(EvaluationReason.PrerequisiteNotMet);
    }

    [Fact]
    public void MeetsIsNotOneOfWhenThePrerequisiteConfigServesNoValue()
    {
        var gateWithoutAValue = new Config { Id = GateId, Key = "gate", Type = ConfigType.Boolean };

        var served = Evaluate(DependentOn(PrerequisiteOn(GateId, "is NOT one of", "true")), gateWithoutAValue);

        served.State.Value.ShouldBe("default");
    }

    [Fact]
    public void DoesNotMeetIsOneOfWhenThePrerequisiteConfigServesNoValue()
    {
        var gateWithoutAValue = new Config { Id = GateId, Key = "gate", Type = ConfigType.Boolean };

        var served = Evaluate(DependentOn(PrerequisiteOn(GateId, "is one of", "true")), gateWithoutAValue);

        served.State.Value.ShouldBe("not-met");
    }

    [Fact]
    public void ServesTheNotMetValueWhenOnlyTheFirstOfTwoPrerequisitesIsNotMet()
    {
        var served = Evaluate(
            DependentOn(PrerequisiteOn(GateId, "is one of", "true"), PrerequisiteOn(SecondGateId, "is one of", "true")),
            FlagServing(GateId, "gate", "false"),
            FlagServing(SecondGateId, "second-gate", "true"));

        served.State.Value.ShouldBe("not-met");
    }

    [Fact]
    public void ServesTheNotMetValueWhenOnlyTheSecondOfTwoPrerequisitesIsNotMet()
    {
        var served = Evaluate(
            DependentOn(PrerequisiteOn(GateId, "is one of", "true"), PrerequisiteOn(SecondGateId, "is one of", "true")),
            FlagServing(GateId, "gate", "true"),
            FlagServing(SecondGateId, "second-gate", "false"));

        served.State.Value.ShouldBe("not-met");
    }

    [Fact]
    public void DoesNotEvaluateTheConfigOfAPrerequisiteAfterTheFirstOneNotMet()
    {
        var logger = new CapturingLogger();

        var served = Evaluate(
            logger,
            DependentOn(PrerequisiteOn(GateId, "is one of", "true"), PrerequisiteOn(SecondGateId, "is one of", "true")),
            FlagServing(GateId, "gate", "false"),
            LoggingWhenEvaluated(FlagServing(SecondGateId, "second-gate", "true")));

        served.State.Value.ShouldBe("not-met");
        logger.Entries.ShouldBeEmpty();
    }

    [Fact]
    public void ChecksThePrerequisitesInListOrder()
    {
        var logger = new CapturingLogger();

        var served = Evaluate(
            logger,
            DependentOn(PrerequisiteOn(SecondGateId, "is one of", "true"), PrerequisiteOn(GateId, "is one of", "true")),
            LoggingWhenEvaluated(FlagServing(GateId, "gate", "true")),
            LoggingWhenEvaluated(FlagServing(SecondGateId, "second-gate", "true")));

        served.State.Value.ShouldBe("default");
        logger.Entries.Count.ShouldBe(2);
        logger.Entries[0].Message.ShouldContain("for config second-gate.");
        logger.Entries[1].Message.ShouldContain("for config gate.");
    }

    [Fact]
    public void RunsTheRulesWhenBothOfTwoPrerequisitesAreMet()
    {
        var served = Evaluate(
            DependentOn(PrerequisiteOn(GateId, "is one of", "true"), PrerequisiteOn(SecondGateId, "is one of", "true")),
            FlagServing(GateId, "gate", "true"),
            FlagServing(SecondGateId, "second-gate", "true"));

        served.State.Value.ShouldBe("default");
    }

    [Fact]
    public void ComparesAPrerequisiteConfigThatFailsItsOwnPrerequisitesByItsNotMetValue()
    {
        var gate = new Config
        {
            Id = GateId,
            Key = "gate",
            Type = ConfigType.Boolean,
            Target = new TargetingRules
            {
                DefaultValue = "true",
                Prerequisites = [PrerequisiteOn(SecondGateId, "is one of", "true")],
                PrerequisitesNotMetValue = "false",
            },
        };

        var served = Evaluate(
            DependentOn(PrerequisiteOn(GateId, "is one of", "true")),
            gate,
            FlagServing(SecondGateId, "second-gate", "false"));

        served.State.Value.ShouldBe("not-met");
        served.Reason.ShouldBe(EvaluationReason.PrerequisiteNotMet);
    }

    [Fact]
    public void KeepsItsOwnReasonWhenARolloutInsideThePrerequisiteConfigWasSkipped()
    {
        var gate = FlagServing(GateId, "gate", "true") with
        {
            Target = new TargetingRules
            {
                DefaultValue = "true",
                Rules = [new PercentageRule { Id = "gate-r0", Order = 0, Percentages = [new PercentageBucket { Id = "gate-r0s0", Percentage = 100, Value = "false" }] }],
            },
        };

        var served = Evaluate(DependentOn(PrerequisiteOn(GateId, "is one of", "true")), new Context(), gate);

        served.State.Value.ShouldBe("default");
        served.Reason.ShouldBe(EvaluationReason.FoundMatch);
    }

    [Fact]
    public void MeetsAChainOfFiveConfigs()
    {
        var served = Evaluate(ChainRequiringTheNext(1), ChainRequiringTheNext(2), ChainRequiringTheNext(3), ChainRequiringTheNext(4), LastOfTheChain(5));

        served.State.Value.ShouldBe("open");
        served.Reason.ShouldBe(EvaluationReason.FoundMatch);
    }

    [Fact]
    public void ServesTheNotMetValueWithoutEvaluatingTheSixthConfigOfAChain()
    {
        var logger = new CapturingLogger();

        var served = Evaluate(
            logger,
            ChainRequiringTheNext(1),
            ChainRequiringTheNext(2),
            ChainRequiringTheNext(3),
            ChainRequiringTheNext(4),
            ChainRequiringTheNext(5),
            LoggingWhenEvaluated(LastOfTheChain(6)));

        served.State.Value.ShouldBe("closed");
        served.State.ValueId.ShouldBe("id-of-closed");
        served.Reason.ShouldBe(EvaluationReason.PrerequisiteNotMet);
        logger.Entries.ShouldBeEmpty();
    }

    [Fact]
    public void MeetsAChainOfSixConfigsEvaluatedFromItsSecondConfig()
    {
        var served = Evaluate(
            ChainRequiringTheNext(2),
            ChainRequiringTheNext(1),
            ChainRequiringTheNext(3),
            ChainRequiringTheNext(4),
            ChainRequiringTheNext(5),
            LastOfTheChain(6));

        served.State.Value.ShouldBe("open");
    }

    [Fact]
    public void ServesTheNotMetValueOfAConfigThatIsItsOwnPrerequisite()
    {
        var served = Evaluate(DependentOn(PrerequisiteOn(DependentId, "is one of", "default")));

        served.State.Value.ShouldBe("not-met");
        served.Reason.ShouldBe(EvaluationReason.PrerequisiteNotMet);
    }

    private static ServedConfig EvaluateInTheStorefront(Config config, Context context) =>
        new ConfigEvaluator(NullLogger.Instance).EvaluateWithReason(
            config, context, null, StorefrontSegments, KeyedById(NewCheckout, ExpressPay));

    private static ServedConfig Evaluate(Config config, params Config[] otherConfigs) =>
        Evaluate(config, User, otherConfigs);

    private static ServedConfig Evaluate(Config config, Context context, params Config[] otherConfigs) =>
        Evaluate(NullLogger.Instance, config, context, otherConfigs);

    private static ServedConfig Evaluate(ILogger logger, Config config, params Config[] otherConfigs) =>
        Evaluate(logger, config, User, otherConfigs);

    private static ServedConfig Evaluate(ILogger logger, Config config, Context context, params Config[] otherConfigs) =>
        new ConfigEvaluator(logger).EvaluateWithReason(
            config, context, null, ConfigEvaluator.NoSegments, KeyedById([config, .. otherConfigs]));

    private static Dictionary<string, Config> KeyedById(params Config[] configs) =>
        configs.ToDictionary(config => config.Id, StringComparer.Ordinal);

    private static AttributeCondition TraitCondition(string trait, string comparison, string targetValue) =>
        new()
        {
            Id = "c",
            Attribute = "traits",
            Trait = trait,
            Operator = comparison,
            TargetType = "text",
            TargetValues = [targetValue],
        };

    private static Prerequisite PrerequisiteOn(string configId, string membership, params string[] targetValues) =>
        new() { ConfigId = configId, Operator = membership, TargetValues = targetValues };

    private static Config FlagServing(string id, string key, string defaultValue) =>
        new() { Id = id, Key = key, Type = ConfigType.Boolean, Target = new TargetingRules { DefaultValue = defaultValue } };

    private static Config LoggingWhenEvaluated(Config config)
    {
        var malformedRule = new ConditionalRule
        {
            Id = "malformed-rule",
            Value = "never served",
            Conditions =
            [
                new AttributeCondition
                {
                    Attribute = "identifier",
                    Operator = "starts with any of",
                    TargetType = "text",
                    TargetValues = [null!],
                },
            ],
        };

        return config with { Target = config.Target with { Rules = [malformedRule] } };
    }

    private static Config DependentOn(params Prerequisite[] prerequisites) =>
        new()
        {
            Id = DependentId,
            Key = "dependent",
            Type = ConfigType.String,
            Target = new TargetingRules
            {
                DefaultValue = "default",
                DefaultValueId = "id-of-default",
                Prerequisites = prerequisites,
                PrerequisitesNotMetValue = "not-met",
                PrerequisitesNotMetValueId = "id-of-not-met",
            },
        };

    private static string ChainConfigId(int position) => $"c{position}000000-0000-4000-8000-000000000000";

    private static Config LastOfTheChain(int position) =>
        new()
        {
            Id = ChainConfigId(position),
            Key = $"chain-{position}",
            Type = ConfigType.String,
            Target = new TargetingRules { DefaultValue = "open", DefaultValueId = "id-of-open" },
        };

    private static Config ChainRequiringTheNext(int position)
    {
        var chainConfig = LastOfTheChain(position);
        return chainConfig with
        {
            Target = chainConfig.Target with
            {
                Prerequisites = [PrerequisiteOn(ChainConfigId(position + 1), "is one of", "open")],
                PrerequisitesNotMetValue = "closed",
                PrerequisitesNotMetValueId = "id-of-closed",
            },
        };
    }
}
