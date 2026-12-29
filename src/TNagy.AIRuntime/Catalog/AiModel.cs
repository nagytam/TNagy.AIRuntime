namespace TNagy.AIRuntime.Catalog;

/// <summary>
/// One release of an AI model. A missing value means the source does not state it. Each older release of a model
/// is a model of its own, so the history of a model is the list of its releases.
/// </summary>
public sealed record AiModel
{
    public AiModel(
        string name,
        string description,
        Modalities inputs = Modalities.None,
        int? contextWindowTokens = null,
        ModelLicense license = ModelLicense.NotStated,
        DateOnly? releaseDate = null,
        IReadOnlyList<BenchmarkScore>? benchmarks = null,
        string? id = null,
        double? intelligence = null,
        ModelDetails? details = null,
        BrowserModel? browser = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(description);
        if (contextWindowTokens is <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(contextWindowTokens), contextWindowTokens, "A context window has at least one token.");
        }

        Id = string.IsNullOrWhiteSpace(id) ? name : id;
        Name = name;
        Description = description;
        Inputs = inputs;
        ContextWindowTokens = contextWindowTokens;
        License = license;
        ReleaseDate = releaseDate;
        Benchmarks = benchmarks ?? [];
        Intelligence = intelligence;
        Details = details ?? ModelDetails.None;
        Browser = browser;
    }

    /// <summary>A copy of this release with the given scores added. A score replaces an earlier one of the same benchmark.</summary>
    public AiModel WithBenchmarks(IEnumerable<BenchmarkScore> scores)
    {
        ArgumentNullException.ThrowIfNull(scores);
        var added = scores.ToList();
        var kept = Benchmarks.Where(existing => added.TrueForAll(score => !string.Equals(score.Name, existing.Name, StringComparison.OrdinalIgnoreCase)));

        return new AiModel(Name, Description, Inputs, ContextWindowTokens, License, ReleaseDate, kept.Concat(added).ToList(), Id, Intelligence, Details, Browser);
    }

    /// <summary>A copy of this release with the given intelligence on the mind map's scale.</summary>
    public AiModel WithIntelligence(double intelligence) =>
        new(Name, Description, Inputs, ContextWindowTokens, License, ReleaseDate, Benchmarks, Id, intelligence, Details, Browser);

    /// <summary>The key the updater matches a release by, such as the OpenRouter id "anthropic/claude-opus-5.5".</summary>
    public string Id { get; }

    public string Name { get; }

    public string Description { get; }

    public Modalities Inputs { get; }

    public int? ContextWindowTokens { get; }

    public ModelLicense License { get; }

    /// <summary>The day the release came out, when the source states it.</summary>
    public DateOnly? ReleaseDate { get; }

    public IReadOnlyList<BenchmarkScore> Benchmarks { get; }

    /// <summary>
    /// The model's intelligence on the scale of the mind map, from 0 to 100. Null while the model is not rated. The
    /// scale is set by the source of the score, see the README.
    /// </summary>
    public double? Intelligence { get; }

    /// <summary>The price, output limit, knowledge cutoff and capabilities of the release, when the source states them.</summary>
    public ModelDetails Details { get; }

    /// <summary>
    /// How this release runs in a web browser, when it is one of the models a browser runs (WebLLM, the Prompt API and the
    /// other browser runtimes). Null for a release that runs only on a server. See <see cref="BrowserModel"/>.
    /// </summary>
    public BrowserModel? Browser { get; }
}
