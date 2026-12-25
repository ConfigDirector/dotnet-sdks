namespace ConfigDirector.Evaluation;

internal sealed record Config
{
    private readonly IReadOnlyList<Variation> _variations = [];

    public string Id { get; init; } = string.Empty;

    public string Key { get; init; } = string.Empty;

    public ConfigType? Type { get; init; }

    public TargetingRules Target { get; init; } = new();

    public IReadOnlyList<Variation> Variations
    {
        get => _variations;
        init => _variations = value ?? [];
    }
}

internal sealed record TargetingRules
{
    private readonly IReadOnlyList<Rule> _rules = [];
    private readonly IReadOnlyList<Prerequisite> _prerequisites = [];

    public string? DefaultValue { get; init; }

    public string? DefaultValueId { get; init; }

    public string? DefaultVariationId { get; init; }

    public IReadOnlyList<Rule> Rules
    {
        get => _rules;
        init => _rules = value ?? [];
    }

    public IReadOnlyList<Prerequisite> Prerequisites
    {
        get => _prerequisites;
        init => _prerequisites = value ?? [];
    }

    public string? PrerequisitesNotMetValue { get; init; }

    public string? PrerequisitesNotMetValueId { get; init; }

    public string? PrerequisitesNotMetVariationId { get; init; }
}
