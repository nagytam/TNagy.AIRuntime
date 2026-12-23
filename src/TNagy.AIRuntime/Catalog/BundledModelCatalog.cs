namespace TNagy.AIRuntime.Catalog;

/// <summary>The model catalog that ships with the library: the releases (Catalog/Data/models.xml) with the benchmark scores (Catalog/Data/benchmarks.xml) applied, both embedded in the assembly.</summary>
public static class BundledModelCatalog
{
    private const string ModelsResource = "TNagy.AIRuntime.Catalog.Data.models.xml";
    private const string BenchmarksResource = "TNagy.AIRuntime.Catalog.Data.benchmarks.xml";

    /// <summary>Reads the bundled releases and applies the bundled benchmark scores to them.</summary>
    public static ModelCatalog Load()
    {
        var catalog = ModelCatalogXml.Read(Open(ModelsResource));
        return BenchmarkFeed.Apply(catalog, BenchmarkFeed.Read(Open(BenchmarksResource)));
    }

    private static Stream Open(string resource) =>
        typeof(BundledModelCatalog).Assembly.GetManifestResourceStream(resource)
        ?? throw new InvalidOperationException($"The embedded resource {resource} is missing.");
}
