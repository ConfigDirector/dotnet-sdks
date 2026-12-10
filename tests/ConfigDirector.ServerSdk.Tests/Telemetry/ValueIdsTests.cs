using ConfigDirector.Telemetry;

namespace ConfigDirector.Tests.Telemetry;

public class ValueIdsTests
{
    private const string Base62 = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz";

    // Taken from the JavaScript SDK's suite: every SDK has to agree on these, or the same config
    // value would be counted as two different ones in the dashboard.
    [Theory]
    [InlineData("hello", "2jbLiz7aDmQcrA8EuwSGIV")]
    [InlineData("world", "510G6Y2s0lTVeSansn7khQ")]
    [InlineData("42", "4MWzvhfJy9K7HJY1IKHSl4")]
    [InlineData("", "1iyAr03mEvQQNyxDk93bYY")]
    public void MatchesWhatTheOtherSdksProduce(string value, string expected) =>
        ValueIds.Generate(value).ShouldBe(expected);

    // These hash to a number small enough that its base62 form is shorter than the fixed width, so
    // the leading zeros have to be written rather than dropped.
    [Theory]
    [InlineData("seek-390", "010X8XvDYFewDdoYu51FIe")]
    [InlineData("seek-1036", "00JiDy9TFP6YEGnY5uFOfM")]
    public void PadsADigestWithLeadingZeroBytes(string value, string expected) =>
        ValueIds.Generate(value).ShouldBe(expected);

    [Theory]
    [InlineData("")]
    [InlineData("x")]
    [InlineData("unicode ☂ café")]
    [InlineData("a much longer value repeated many times")]
    public void IsAlwaysTheSameLength(string value) =>
        ValueIds.Generate(value).Length.ShouldBe(ValueIds.ValueIdLength);

    [Fact]
    public void UsesOnlyBase62Characters() =>
        ValueIds.Generate("hello").ShouldAllBe(character => Base62.Contains(character));

    [Fact]
    public void IsDeterministic() =>
        ValueIds.Generate("my-value").ShouldBe(ValueIds.Generate("my-value"));

    [Fact]
    public void DifferentValuesProduceDifferentIds() =>
        ValueIds.Generate("value-a").ShouldNotBe(ValueIds.Generate("value-b"));

    // A digest taken over some other encoding would not match the other SDKs.
    [Fact]
    public void HashesTheUtf8Encoding() =>
        ValueIds.Generate("café").ShouldNotBe(ValueIds.Generate("cafe"));
}
