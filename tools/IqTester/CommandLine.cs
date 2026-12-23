using System.Globalization;

using TNagy.AIRuntime.Benchmarks.Iq;

namespace IqTester;

/// <summary>The command line of the IQ tester.</summary>
internal sealed record CommandLine(
    IReadOnlyList<string> Models,
    int Limit,
    TimeSpan QuestionTimeout,
    string OutputPath,
    bool ListOnly,
    bool InstallOllama,
    string? OllamaVersion,
    bool ListAvailable,
    bool PullAll,
    IReadOnlyList<string> PullNames,
    bool PullTestDelete,
    int Parallel,
    double MinFreeGb,
    double MinRamGb,
    string CacheDir,
    long MaxCacheBytes)
{
    public const string Usage =
        "Usage: IqTester [--list] [--install-ollama [--ollama-version <v>]]\n" +
        "               [--list-available] [--pull-all | --pull <name>]...\n" +
        "               [--pull-test-delete] [--parallel 1-4] [--min-free-gb <n>] [--min-ram-gb <n>]\n" +
        "               [--cache-dir <path>] [--max-cache-size <n>TB|GB|MB]\n" +
        "               [--model <name-part>]... [--limit <questions>] [--timeout <seconds>] [--out <file.json>]";

    public static CommandLine? Parse(string[] args)
    {
        var models = new List<string>();
        var limit = IqBank.Items.Count;
        var timeout = TimeSpan.FromSeconds(180);
        var output = Path.Combine("results", $"iq-results-{DateTime.Now:yyyyMMdd-HHmmss}.json");
        var listOnly = false;
        var installOllama = false;
        string? ollamaVersion = null;
        var listAvailable = false;
        var pullAll = false;
        var pullNames = new List<string>();
        var pullTestDelete = false;
        var parallel = 1;
        var minFreeGb = 20.0;
        var minRamGb = 16.0;
        var cacheDir = "/media/maxwd/tmp/AIRuntimeCache";
        var maxCacheBytes = 10_000_000_000_000L;

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            var hasValue = i + 1 < args.Length;
            switch (arg)
            {
                case "--list":
                    listOnly = true;
                    break;
                case "--install-ollama":
                    installOllama = true;
                    break;
                case "--ollama-version" when hasValue:
                    ollamaVersion = args[++i];
                    installOllama = true;
                    break;
                case "--list-available":
                    listAvailable = true;
                    break;
                case "--pull-all":
                    pullAll = true;
                    break;
                case "--pull" when hasValue:
                    pullNames.Add(args[++i]);
                    break;
                case "--pull-test-delete":
                    pullTestDelete = true;
                    break;
                case "--parallel" when hasValue && int.TryParse(args[++i], out var p) && p is >= 1 and <= 4:
                    parallel = p;
                    break;
                case "--min-free-gb" when hasValue && double.TryParse(args[++i], NumberStyles.Float, CultureInfo.InvariantCulture, out var free) && free >= 0:
                    minFreeGb = free;
                    break;
                case "--min-ram-gb" when hasValue && double.TryParse(args[++i], NumberStyles.Float, CultureInfo.InvariantCulture, out var ram) && ram >= 0:
                    minRamGb = ram;
                    break;
                case "--cache-dir" when hasValue:
                    cacheDir = args[++i];
                    break;
                case "--max-cache-size" when hasValue && ParseSize(args[++i]) is { } size:
                    maxCacheBytes = size;
                    break;
                case "--model" when hasValue:
                    models.Add(args[++i]);
                    break;
                case "--limit" when hasValue && int.TryParse(args[++i], out var count) && count > 0:
                    limit = count;
                    break;
                case "--timeout" when hasValue
                    && double.TryParse(args[++i], NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) && seconds > 0:
                    timeout = TimeSpan.FromSeconds(seconds);
                    break;
                case "--out" when hasValue:
                    output = args[++i];
                    break;
                default:
                    return null;
            }
        }

        if (pullTestDelete && !pullAll && pullNames.Count == 0)
        {
            return null;
        }

        return new CommandLine(models, limit, timeout, output, listOnly, installOllama, ollamaVersion, listAvailable,
            pullAll, pullNames, pullTestDelete, parallel, minFreeGb, minRamGb, cacheDir, maxCacheBytes);
    }

    /// <summary>A size such as "10TB", "500 GB" or "750MB", in decimal units; null when it is not a size.</summary>
    private static long? ParseSize(string text)
    {
        var match = System.Text.RegularExpressions.Regex.Match(text.Trim(), @"^(\d+(?:\.\d+)?)\s*(TB|GB|MB)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (!match.Success || !double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var amount))
        {
            return null;
        }

        var unit = match.Groups[2].Value.ToUpperInvariant() switch
        {
            "TB" => 1_000_000_000_000.0,
            "GB" => 1_000_000_000.0,
            _ => 1_000_000.0,
        };
        return (long)(amount * unit);
    }
}
