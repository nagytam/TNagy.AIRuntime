namespace TNagy.AIRuntime.Catalog;

/// <summary>A company that publishes AI models, with its models and the page they were read from.</summary>
public sealed record Publisher
{
    public Publisher(string name, Uri source, IReadOnlyList<AiModel> models)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(models);

        Name = name;
        Source = source;
        Models = models;
    }

    public string Name { get; }

    public Uri Source { get; }

    public IReadOnlyList<AiModel> Models { get; }
}
