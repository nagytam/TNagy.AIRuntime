namespace TNagy.AIRuntime.Catalog;

/// <summary>
/// One benchmark result of a model, as published by its maker or a benchmark site. The source names where the score
/// was read, and the date is the day the source showed it, when it says so.
/// </summary>
public sealed record BenchmarkScore
{
    public BenchmarkScore(string name, double score, string? source = null, Uri? sourceUrl = null, DateOnly? asOf = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name;
        Score = score;
        Source = string.IsNullOrWhiteSpace(source) ? null : source;
        SourceUrl = sourceUrl;
        AsOf = asOf;
    }

    public string Name { get; }

    public double Score { get; }

    /// <summary>Where the score was read, such as a leaderboard's name. Null when the source does not say.</summary>
    public string? Source { get; }

    public Uri? SourceUrl { get; }

    /// <summary>The day the source showed the score. Null when the source does not show a date.</summary>
    public DateOnly? AsOf { get; }
}
