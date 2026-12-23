using System.Text.Json;

namespace TNagy.AIRuntime.Benchmarks;

/// <summary>One published benchmark result, as its source reports it.</summary>
/// <param name="Benchmark">The benchmark's name, such as "IFEval" or "MMLU".</param>
/// <param name="Score">The score, in <paramref name="Metric"/>.</param>
/// <param name="Metric">What the score measures, as the source names it, such as "accuracy" or "normalized score (%)".</param>
/// <param name="Setting">The evaluation setting, such as "5-shot", or null when the source gives none.</param>
public sealed record PublishedResult(string Benchmark, double Score, string Metric, string? Setting = null);

/// <summary>The published results of one model, and the page they were published on.</summary>
/// <param name="ModelId">The model's id in the catalog that uses this data, such as a WebLLM model id.</param>
/// <param name="Source">The page the results come from, such as a model card or a leaderboard.</param>
/// <param name="Results">The results, in the order the source lists them.</param>
public sealed record PublishedModelResults(string ModelId, string Source, IReadOnlyList<PublishedResult> Results);

/// <summary>
/// Published benchmark results for models, keyed by model id. These are the results the model's publisher or a leaderboard
/// reports. They are not measured by this library. The data is the embedded file Data/published-results.json.
/// </summary>
public sealed class PublishedResultCatalog
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
    };

    private readonly Dictionary<string, PublishedModelResults> byId;

    /// <summary>Creates a catalog from the results of several models. Each model id must be unique.</summary>
    /// <exception cref="ArgumentException">Two entries have the same model id.</exception>
    public PublishedResultCatalog(IEnumerable<PublishedModelResults> models)
    {
        Models = models.ToList();
        byId = new Dictionary<string, PublishedModelResults>(StringComparer.OrdinalIgnoreCase);
        foreach (var model in Models)
        {
            if (!byId.TryAdd(model.ModelId, model))
            {
                throw new ArgumentException($"The model id '{model.ModelId}' occurs more than once.", nameof(models));
            }
        }
    }

    /// <summary>Every model's results, in the order the data lists them.</summary>
    public IReadOnlyList<PublishedModelResults> Models { get; }

    /// <summary>Loads the published results that ship with the library.</summary>
    public static PublishedResultCatalog Load()
    {
        using var stream = typeof(PublishedResultCatalog).Assembly.GetManifestResourceStream("TNagy.AIRuntime.Benchmarks.Data.published-results.json")
            ?? throw new InvalidOperationException("The embedded published-results data is missing.");
        using var reader = new StreamReader(stream);
        return Parse(reader.ReadToEnd());
    }

    /// <summary>Reads the catalog from JSON: an object with a "models" array of { id, source, results }.</summary>
    /// <exception cref="JsonException">The JSON is not a valid catalog, a score is not a finite number, or an id is repeated.</exception>
    public static PublishedResultCatalog Parse(string json)
    {
        var file = JsonSerializer.Deserialize<CatalogFile>(json, Options)
            ?? throw new JsonException("The published results are empty.");
        var models = (file.Models ?? []).Select(model =>
        {
            if (string.IsNullOrWhiteSpace(model.Id))
            {
                throw new JsonException("A model in the published results has no id.");
            }
            var results = (model.Results ?? []).Select(result =>
            {
                if (string.IsNullOrWhiteSpace(result.Benchmark))
                {
                    throw new JsonException($"A result of '{model.Id}' has no benchmark name.");
                }
                if (!double.IsFinite(result.Score))
                {
                    throw new JsonException($"The {result.Benchmark} score of '{model.Id}' is not a finite number.");
                }
                return new PublishedResult(result.Benchmark, result.Score, result.Metric ?? string.Empty, result.Setting);
            }).ToList();
            return new PublishedModelResults(model.Id, model.Source ?? string.Empty, results);
        }).ToList();
        try
        {
            return new PublishedResultCatalog(models);
        }
        catch (ArgumentException exception)
        {
            throw new JsonException(exception.Message, exception);
        }
    }

    /// <summary>The published results of one model, or null when the catalog has none for it. Ids match without case.</summary>
    public PublishedModelResults? For(string modelId) =>
        byId.TryGetValue(modelId, out var model) ? model : null;

    private sealed class CatalogFile
    {
        public List<CatalogModel>? Models { get; set; }
    }

    private sealed class CatalogModel
    {
        public string Id { get; set; } = string.Empty;

        public string? Source { get; set; }

        public List<CatalogResult>? Results { get; set; }
    }

    private sealed class CatalogResult
    {
        public string Benchmark { get; set; } = string.Empty;

        public double Score { get; set; }

        public string? Metric { get; set; }

        public string? Setting { get; set; }
    }
}
