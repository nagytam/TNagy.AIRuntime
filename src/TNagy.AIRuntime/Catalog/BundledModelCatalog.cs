namespace TNagy.AIRuntime.Catalog;

/// <summary>The model catalog that ships with the library (Catalog/Data/models.xml), embedded in the assembly.</summary>
public static class BundledModelCatalog
{
    private const string ResourceName = "TNagy.AIRuntime.Catalog.Data.models.xml";

    /// <summary>Reads the bundled catalog.</summary>
    public static ModelCatalog Load()
    {
        using var stream = typeof(BundledModelCatalog).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"The embedded resource {ResourceName} is missing.");
        return ModelCatalogXml.Read(stream);
    }
}
