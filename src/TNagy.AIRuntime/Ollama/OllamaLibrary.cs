using System.Reflection;

namespace TNagy.AIRuntime.Ollama;

/// <summary>
/// The names of the models in the Ollama library, read from the list embedded in the library (Catalog/ollama-models.txt, one
/// name per line, taken from https://ollama.com/library). The list is a snapshot: a name that is new on the library, or gone
/// from it, shows up only after the list is refreshed.
/// </summary>
public static class OllamaLibrary
{
    private const string ResourceName = "TNagy.AIRuntime.Ollama.Catalog.ollama-models.txt";

    /// <summary>The library's model names, sorted, without duplicates.</summary>
    public static IReadOnlyList<string> Names { get; } = Read();

    private static IReadOnlyList<string> Read()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"The embedded Ollama model list '{ResourceName}' is missing.");
        using var reader = new StreamReader(stream);
        var names = new List<string>();
        while (reader.ReadLine() is { } line)
        {
            var name = line.Trim();
            if (name.Length > 0)
            {
                names.Add(name);
            }
        }

        return names.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
    }
}
