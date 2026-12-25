namespace ConfigDirector.Evaluation;

internal sealed record Prerequisite
{
    private readonly IReadOnlyList<string> _targetValues = [];

    public string ConfigId { get; init; } = string.Empty;

    public string Operator { get; init; } = string.Empty;

    public IReadOnlyList<string> TargetValues
    {
        get => _targetValues;
        init => _targetValues = value ?? [];
    }
}
