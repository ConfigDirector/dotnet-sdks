using OpenFeature.Constant;

namespace ConfigDirector.OpenFeature.Tests;

public class ResolutionsTests
{
    [Fact]
    public void ResolvesAPrerequisiteNotMetEvaluationToItsNotMetValueWithTheReasonDefaultAndItsValueId()
    {
        var evaluation = new ConfigEvaluation
        {
            Key = "express-pay",
            Value = false,
            ValueId = "value-id-express-pay-disabled",
            IsDefault = false,
            Reason = EvaluationReason.PrerequisiteNotMet,
        };

        var details = Resolutions.Of("express-pay", false, evaluation);

        details.FlagKey.ShouldBe("express-pay");
        details.Value.ShouldBeFalse();
        details.Variant.ShouldBe("value-id-express-pay-disabled");
        details.Reason.ShouldBe(Reason.Default);
        details.ErrorType.ShouldBe(ErrorType.None);
    }
}
