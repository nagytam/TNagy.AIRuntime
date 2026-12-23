namespace TNagy.AIRuntime.Catalog;

/// <summary>What the visitor wants to see. The default filter matches every model.</summary>
public sealed record ModelFilter(string SearchText = "", Modalities RequiredInputs = Modalities.None, bool OpenWeightsOnly = false)
{
    public static ModelFilter All { get; } = new();

    /// <summary>True when the model of the publisher passes every part of the filter.</summary>
    public bool Matches(Publisher publisher, AiModel model)
    {
        ArgumentNullException.ThrowIfNull(publisher);
        ArgumentNullException.ThrowIfNull(model);

        var text = SearchText.Trim();
        return (text.Length == 0
                || model.Name.Contains(text, StringComparison.OrdinalIgnoreCase)
                || publisher.Name.Contains(text, StringComparison.OrdinalIgnoreCase))
            && (model.Inputs & RequiredInputs) == RequiredInputs
            && (!OpenWeightsOnly || model.License == ModelLicense.OpenWeights);
    }
}
