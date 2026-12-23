using System.Text.Json;
using System.Text.Json.Serialization;

using TNagy.AIRuntime.Benchmarks.Iq;

namespace IqTester;

/// <summary>The result file: the test's settings and the results of every model, scored models best first, then the failed ones.</summary>
internal sealed record ResultFile(
    DateTimeOffset Generated,
    int Questions,
    IReadOnlyList<string> Areas,
    double AverageHumanAccuracy,
    IReadOnlyList<IqModelResult> Models,
    IReadOnlyList<IqModelResult> NotScored);

internal static class ResultJson
{
    public static JsonSerializerOptions Options { get; } = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };
}
