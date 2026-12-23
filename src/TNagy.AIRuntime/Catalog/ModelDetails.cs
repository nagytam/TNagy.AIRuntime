namespace TNagy.AIRuntime.Catalog;

/// <summary>
/// What a release costs and what it can do, as its provider states it. A missing value means the source does not state it,
/// and a flag is false only when the source lists the capability as not offered.
/// </summary>
public sealed record ModelDetails(
    double? InputPricePerMillion = null,
    double? OutputPricePerMillion = null,
    int? MaxOutputTokens = null,
    DateOnly? KnowledgeCutoff = null,
    bool? SupportsTools = null,
    bool? SupportsReasoning = null,
    double? ParametersBillions = null)
{
    /// <summary>The details of a release the source does not describe.</summary>
    public static ModelDetails None { get; } = new();
}
