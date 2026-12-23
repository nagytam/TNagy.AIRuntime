using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TNagy.AIRuntime.Benchmarks;

/// <summary>
/// The benchmark scores this library ships with: the IQ results measured here and published scores found for the models.
/// The data is the embedded file Data/benchmarks.json.
/// </summary>
public sealed class BenchmarkCatalog
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
        ReadCommentHandling = JsonCommentHandling.Skip,
    };

    /// <summary>Creates a catalog from scores, models and the models that could not be measured.</summary>
    public BenchmarkCatalog(IEnumerable<ModelBenchmark> entries, IEnumerable<ModelInfo>? models = null, IEnumerable<UnmeasuredModel>? notMeasured = null)
    {
        Entries = entries.ToList();
        Models = (models ?? []).ToList();
        NotMeasured = (notMeasured ?? []).ToList();
    }

    /// <summary>Every score, in the order the data lists them.</summary>
    public IReadOnlyList<ModelBenchmark> Entries { get; }

    /// <summary>The models with their details: provider, family, size, quantization, context length and digest.</summary>
    public IReadOnlyList<ModelInfo> Models { get; }

    /// <summary>The models and providers that could not be measured, with the reason.</summary>
    public IReadOnlyList<UnmeasuredModel> NotMeasured { get; }

    /// <summary>Loads the scores that ship with the library.</summary>
    public static BenchmarkCatalog Load()
    {
        using var stream = typeof(BenchmarkCatalog).Assembly.GetManifestResourceStream("TNagy.AIRuntime.Benchmarks.Data.benchmarks.json")
            ?? throw new InvalidOperationException("The embedded benchmark data is missing.");
        using var reader = new StreamReader(stream);
        return Parse(reader.ReadToEnd());
    }

    /// <summary>Reads the catalog from JSON: an object with "entries", "models" and "notMeasured" arrays.</summary>
    /// <exception cref="JsonException">The JSON is not a valid catalog, or a score is out of range.</exception>
    public static BenchmarkCatalog Parse(string json)
    {
        var file = JsonSerializer.Deserialize<CatalogFile>(json, Options)
            ?? throw new JsonException("The benchmark data is empty.");
        var entries = (file.Entries ?? []).Select(entry =>
        {
            try
            {
                return ModelBenchmark.Create(entry.ModelName, entry.Version, entry.Category, entry.Benchmark, entry.Score, entry.Source, entry.Note,
                    entry.Details?.AsReadOnly());
            }
            catch (ArgumentException exception)
            {
                throw new JsonException(exception.Message, exception);
            }
        });
        var models = (file.Models ?? []).Select(model => new ModelInfo(model.Provider, model.Name, model.Family, model.Parameters,
            model.Quantization, model.SizeBytes, model.ContextLength, model.Digest));
        var notMeasured = (file.NotMeasured ?? []).Select(item => new UnmeasuredModel(item.Provider, item.Name, item.Reason));
        return new BenchmarkCatalog(entries, models, notMeasured);
    }

    /// <summary>The scores of one model, matched by name without the tag, for example "qwen3.5" or "qwen3.5:latest".</summary>
    public IEnumerable<ModelBenchmark> For(string modelName)
    {
        var name = modelName.Split(':')[0];
        return Entries.Where(entry => string.Equals(entry.ModelName, name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The highest score a benchmark has in the catalog, or null when none has one.</summary>
    public ModelBenchmark? Best(BenchmarkName benchmark) =>
        Entries.Where(entry => entry.Benchmark == benchmark).OrderByDescending(entry => entry.Score).FirstOrDefault();

    private sealed class CatalogFile
    {
        [JsonPropertyName("entries")]
        public List<CatalogEntry>? Entries { get; set; }

        public List<CatalogModel>? Models { get; set; }

        public List<CatalogNotMeasured>? NotMeasured { get; set; }
    }

    private sealed class CatalogModel
    {
        public string Provider { get; set; } = string.Empty;

        public string Name { get; set; } = string.Empty;

        public string Family { get; set; } = string.Empty;

        public string Parameters { get; set; } = string.Empty;

        public string Quantization { get; set; } = string.Empty;

        public long SizeBytes { get; set; }

        public int ContextLength { get; set; }

        public string Digest { get; set; } = string.Empty;
    }

    private sealed class CatalogNotMeasured
    {
        public string Provider { get; set; } = string.Empty;

        public string Name { get; set; } = string.Empty;

        public string Reason { get; set; } = string.Empty;
    }

    private sealed class CatalogEntry
    {
        public string ModelName { get; set; } = string.Empty;

        public string Version { get; set; } = string.Empty;

        public BenchmarkCategory Category { get; set; }

        public BenchmarkName Benchmark { get; set; }

        public double Score { get; set; }

        public string? Source { get; set; }

        public string? Note { get; set; }

        public Dictionary<string, string>? Details { get; set; }
    }
}

/// <summary>A model in the catalog with its size, quantization, context length and digest.</summary>
public sealed record ModelInfo(string Provider, string Name, string Family, string Parameters, string Quantization, long SizeBytes, int ContextLength, string Digest);

/// <summary>A model or provider that could not be measured, and why.</summary>
public sealed record UnmeasuredModel(string Provider, string Name, string Reason);
