using System.Globalization;
using System.Xml.Linq;

namespace TNagy.AIRuntime.Catalog;

/// <summary>One score of the benchmark feed, with the id of the release it belongs to.</summary>
public sealed record BenchmarkEntry(string ModelId, BenchmarkScore Score);

/// <summary>
/// Reads the benchmark feed (Catalog/Data/benchmarks.xml), the separate feed of benchmark results. Every score names its
/// source and, when the source shows one, the date. The feed is kept apart from models.xml.
/// </summary>
public static class BenchmarkFeed
{
    private const string DateFormat = "yyyy-MM-dd";

    /// <summary>
    /// The benchmark whose score is the release's intelligence on the mind map's scale, 0 to 100. The version of the
    /// index is kept in the source of the score.
    /// </summary>
    public const string IntelligenceBenchmark = "Artificial Analysis Intelligence Index";

    public static IReadOnlyList<BenchmarkEntry> Read(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);

        var root = XDocument.Load(stream).Root
            ?? throw new InvalidDataException("The benchmark feed has no root element.");
        if (root.Name.LocalName != "benchmarkFeed")
        {
            throw new InvalidDataException($"The benchmark feed root is '{root.Name.LocalName}', not 'benchmarkFeed'.");
        }

        return root.Elements("score")
            .Select(score => new BenchmarkEntry(
                Required(score, "model"),
                new BenchmarkScore(
                    Required(score, "benchmark"),
                    double.Parse(Required(score, "value"), CultureInfo.InvariantCulture),
                    score.Attribute("source")?.Value,
                    score.Attribute("sourceUrl") is { } url ? new Uri(url.Value, UriKind.Absolute) : null,
                    score.Attribute("asOf") is { } asOf ? DateOnly.ParseExact(asOf.Value, DateFormat, CultureInfo.InvariantCulture) : null)))
            .ToList();
    }

    /// <summary>Adds the feed's scores to the releases they name. A feed entry for an unknown release is an error.</summary>
    public static ModelCatalog Apply(ModelCatalog catalog, IReadOnlyList<BenchmarkEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(entries);

        var releases = catalog.Publishers.SelectMany(publisher => publisher.Models).Select(model => model.Id).ToHashSet(StringComparer.Ordinal);
        var unknown = entries.Select(entry => entry.ModelId).Where(id => !releases.Contains(id)).Distinct().ToList();
        if (unknown.Count > 0)
        {
            throw new InvalidDataException("The benchmark feed names releases that are not in the catalog: " + string.Join(", ", unknown));
        }

        var scoresById = entries.GroupBy(entry => entry.ModelId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Select(entry => entry.Score).ToList(), StringComparer.Ordinal);

        return catalog with
        {
            Publishers = catalog.Publishers
                .Select(publisher => new Publisher(
                    publisher.Name,
                    publisher.Source,
                    publisher.Models
                        .Select(model => scoresById.TryGetValue(model.Id, out var scores) ? WithScores(model, scores) : model)
                        .ToList()))
                .ToList(),
        };
    }

    private static AiModel WithScores(AiModel model, IReadOnlyList<BenchmarkScore> scores)
    {
        var updated = model.WithBenchmarks(scores);
        var intelligence = scores.FirstOrDefault(score => string.Equals(score.Name, IntelligenceBenchmark, StringComparison.OrdinalIgnoreCase));
        return intelligence is null ? updated : updated.WithIntelligence(intelligence.Score);
    }

    private static string Required(XElement element, string name) =>
        element.Attribute(name)?.Value ?? throw new InvalidDataException($"A benchmark score has no '{name}' attribute.");
}
