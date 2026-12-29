using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace TNagy.AIRuntime.Catalog;

/// <summary>
/// Reads and writes the model catalog file (Data/models.xml). The updater writes it and the app reads it. The file has
/// one modelCatalog element, one publisher element per publisher and one model element per model release:
/// <code>
/// &lt;modelCatalog asOf="2026-12-14"&gt;
///   &lt;publisher name="Anthropic" source="https://..."&gt;
///     &lt;model id="anthropic/claude-opus-5.5" name="Claude Opus 5.5" releaseDate="2026-09-22" ...&gt;
///       &lt;benchmark name="..." score="92.5" /&gt;
///     &lt;/model&gt;
///   &lt;/publisher&gt;
/// &lt;/modelCatalog&gt;
/// </code>
/// </summary>
public static class ModelCatalogXml
{
    private const string CatalogElement = "modelCatalog";
    private const string PublisherElement = "publisher";
    private const string ModelElement = "model";
    private const string BenchmarkElement = "benchmark";
    private const string BrowserElement = "browser";
    private const string DateFormat = "yyyy-MM-dd";

    public static ModelCatalog Read(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);

        try
        {
            var root = XDocument.Load(stream).Root;
            if (root is null || root.Name.LocalName != CatalogElement)
            {
                throw new InvalidDataException($"The model catalog must start with <{CatalogElement}>.");
            }

            var asOf = DateOnly.ParseExact(Required(root, "asOf"), DateFormat, CultureInfo.InvariantCulture);
            var publishers = root.Elements(PublisherElement)
                .Select(publisher => new Publisher(
                    Required(publisher, "name"),
                    new Uri(Required(publisher, "source"), UriKind.Absolute),
                    publisher.Elements(ModelElement).Select(ReadModel).ToList()))
                .ToList();

            return new ModelCatalog(asOf, publishers);
        }
        catch (Exception exception) when (exception is FormatException or XmlException or UriFormatException or ArgumentException)
        {
            throw new InvalidDataException("The model catalog file is not valid.", exception);
        }
    }

    /// <summary>Writes the catalog as UTF-8 XML with an indented layout, so the diffs of the updater stay readable.</summary>
    public static void Write(ModelCatalog catalog, Stream stream)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(stream);

        var root = new XElement(CatalogElement, new XAttribute("asOf", catalog.AsOf.ToString(DateFormat, CultureInfo.InvariantCulture)));
        foreach (var publisher in catalog.Publishers)
        {
            root.Add(new XElement(PublisherElement,
                new XAttribute("name", publisher.Name),
                new XAttribute("source", publisher.Source.AbsoluteUri),
                publisher.Models.Select(WriteModel)));
        }

        var settings = new XmlWriterSettings { Indent = true, IndentChars = "  ", Encoding = new System.Text.UTF8Encoding(false) };
        using var writer = XmlWriter.Create(stream, settings);
        new XDocument(new XDeclaration("1.0", "utf-8", null), root).Save(writer);
    }

    private static AiModel ReadModel(XElement model)
    {
        var benchmarks = model.Elements(BenchmarkElement)
            .Select(benchmark => new BenchmarkScore(
                Required(benchmark, "name"),
                double.Parse(Required(benchmark, "score"), CultureInfo.InvariantCulture),
                benchmark.Attribute("source")?.Value,
                benchmark.Attribute("sourceUrl") is { } sourceUrl ? new Uri(sourceUrl.Value, UriKind.Absolute) : null,
                benchmark.Attribute("asOf") is { } asOf ? DateOnly.ParseExact(asOf.Value, DateFormat, CultureInfo.InvariantCulture) : null))
            .ToList();

        var releaseDate = model.Attribute("releaseDate")?.Value is { } date
            ? DateOnly.ParseExact(date, DateFormat, CultureInfo.InvariantCulture)
            : (DateOnly?)null;

        return new AiModel(
            name: Required(model, "name"),
            description: model.Attribute("description")?.Value ?? string.Empty,
            inputs: ParseInputs(model.Attribute("inputs")?.Value),
            contextWindowTokens: model.Attribute("contextWindowTokens") is { } tokens
                ? int.Parse(tokens.Value, CultureInfo.InvariantCulture)
                : null,
            license: model.Attribute("license") is { } license
                ? Enum.Parse<ModelLicense>(license.Value, ignoreCase: false)
                : ModelLicense.NotStated,
            releaseDate: releaseDate,
            benchmarks: benchmarks,
            id: model.Attribute("id")?.Value,
            intelligence: model.Attribute("intelligence") is { } intelligence
                ? double.Parse(intelligence.Value, CultureInfo.InvariantCulture)
                : null,
            details: ReadDetails(model),
            browser: model.Element(BrowserElement) is { } browser ? ReadBrowser(browser) : null);
    }

    private static BrowserModel ReadBrowser(XElement browser) => new(
        Required(browser, "runtime"),
        Languages: browser.Attribute("languages")?.Value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [],
        MemoryMb: OptionalDouble(browser, "memoryMb"),
        Tuning: browser.Attribute("tuning") is { } tuning ? Enum.Parse<ModelTuning>(tuning.Value, ignoreCase: false) : ModelTuning.Instruct,
        NativeToolSupport: browser.Attribute("nativeToolSupport")?.Value,
        Score: OptionalDouble(browser, "score"),
        ScoreIsBenchmarked: OptionalBool(browser, "scoreIsBenchmarked") ?? false,
        ScoreSource: browser.Attribute("scoreSource")?.Value,
        LicenseName: browser.Attribute("licenseName")?.Value,
        LicenseUrl: browser.Attribute("licenseUrl") is { } url ? new Uri(url.Value, UriKind.Absolute) : null,
        LicenseRestricted: OptionalBool(browser, "licenseRestricted") ?? false);

    private static ModelDetails ReadDetails(XElement model) => new(
        InputPricePerMillion: OptionalDouble(model, "inputPricePerMillion"),
        OutputPricePerMillion: OptionalDouble(model, "outputPricePerMillion"),
        MaxOutputTokens: model.Attribute("maxOutputTokens") is { } maxOutput
            ? int.Parse(maxOutput.Value, CultureInfo.InvariantCulture)
            : null,
        KnowledgeCutoff: model.Attribute("knowledgeCutoff") is { } cutoff
            ? DateOnly.ParseExact(cutoff.Value, DateFormat, CultureInfo.InvariantCulture)
            : null,
        SupportsTools: OptionalBool(model, "supportsTools"),
        SupportsReasoning: OptionalBool(model, "supportsReasoning"),
        ParametersBillions: OptionalDouble(model, "parametersBillions"));

    private static double? OptionalDouble(XElement element, string attribute) =>
        element.Attribute(attribute) is { } value ? double.Parse(value.Value, CultureInfo.InvariantCulture) : null;

    private static bool? OptionalBool(XElement element, string attribute) =>
        element.Attribute(attribute) is { } value ? bool.Parse(value.Value) : null;

    private static void AddDetails(XElement element, ModelDetails details)
    {
        if (details.InputPricePerMillion is { } input)
        {
            element.Add(new XAttribute("inputPricePerMillion", input.ToString("0.####", CultureInfo.InvariantCulture)));
        }

        if (details.OutputPricePerMillion is { } output)
        {
            element.Add(new XAttribute("outputPricePerMillion", output.ToString("0.####", CultureInfo.InvariantCulture)));
        }

        if (details.MaxOutputTokens is { } maxOutput)
        {
            element.Add(new XAttribute("maxOutputTokens", maxOutput.ToString(CultureInfo.InvariantCulture)));
        }

        if (details.KnowledgeCutoff is { } cutoff)
        {
            element.Add(new XAttribute("knowledgeCutoff", cutoff.ToString(DateFormat, CultureInfo.InvariantCulture)));
        }

        if (details.SupportsTools is { } tools)
        {
            element.Add(new XAttribute("supportsTools", tools ? "true" : "false"));
        }

        if (details.SupportsReasoning is { } reasoning)
        {
            element.Add(new XAttribute("supportsReasoning", reasoning ? "true" : "false"));
        }

        if (details.ParametersBillions is { } parameters)
        {
            element.Add(new XAttribute("parametersBillions", parameters.ToString("0.###", CultureInfo.InvariantCulture)));
        }
    }

    private static XElement WriteModel(AiModel model)
    {
        var element = new XElement(ModelElement,
            new XAttribute("id", model.Id),
            new XAttribute("name", model.Name),
            new XAttribute("description", model.Description),
            new XAttribute("inputs", FormatInputs(model.Inputs)),
            new XAttribute("license", model.License.ToString()));

        if (model.ContextWindowTokens is { } tokens)
        {
            element.Add(new XAttribute("contextWindowTokens", tokens.ToString(CultureInfo.InvariantCulture)));
        }

        if (model.Intelligence is { } intelligence)
        {
            element.Add(new XAttribute("intelligence", intelligence.ToString("0.##", CultureInfo.InvariantCulture)));
        }

        if (model.ReleaseDate is { } releaseDate)
        {
            element.Add(new XAttribute("releaseDate", releaseDate.ToString(DateFormat, CultureInfo.InvariantCulture)));
        }

        AddDetails(element, model.Details);

        if (model.Browser is { } browser)
        {
            element.Add(WriteBrowser(browser));
        }

        element.Add(model.Benchmarks.Select(benchmark => new XElement(BenchmarkElement,
            new XAttribute("name", benchmark.Name),
            new XAttribute("score", benchmark.Score.ToString("0.###", CultureInfo.InvariantCulture)),
            benchmark.Source is null ? null : new XAttribute("source", benchmark.Source),
            benchmark.SourceUrl is null ? null : new XAttribute("sourceUrl", benchmark.SourceUrl.AbsoluteUri),
            benchmark.AsOf is null ? null : new XAttribute("asOf", benchmark.AsOf.Value.ToString(DateFormat, CultureInfo.InvariantCulture)))));

        return element;
    }

    private static XElement WriteBrowser(BrowserModel browser)
    {
        var element = new XElement(BrowserElement,
            new XAttribute("runtime", browser.Runtime),
            new XAttribute("tuning", browser.Tuning.ToString()));

        if (browser.Languages.Count > 0)
        {
            element.Add(new XAttribute("languages", string.Join(';', browser.Languages)));
        }

        if (browser.MemoryMb is { } memory)
        {
            element.Add(new XAttribute("memoryMb", memory.ToString("0.##", CultureInfo.InvariantCulture)));
        }

        if (browser.NativeToolSupport is { } tools)
        {
            element.Add(new XAttribute("nativeToolSupport", tools));
        }

        if (browser.Score is { } score)
        {
            element.Add(new XAttribute("score", score.ToString("0.##", CultureInfo.InvariantCulture)));
        }

        element.Add(new XAttribute("scoreIsBenchmarked", browser.ScoreIsBenchmarked ? "true" : "false"));

        if (browser.ScoreSource is { } source)
        {
            element.Add(new XAttribute("scoreSource", source));
        }

        if (browser.LicenseName is { } license)
        {
            element.Add(new XAttribute("licenseName", license));
        }

        if (browser.LicenseUrl is { } url)
        {
            element.Add(new XAttribute("licenseUrl", url.AbsoluteUri));
        }

        if (browser.LicenseRestricted)
        {
            element.Add(new XAttribute("licenseRestricted", "true"));
        }

        return element;
    }

    private static Modalities ParseInputs(string? value)
    {
        var inputs = Modalities.None;
        foreach (var word in (value ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            inputs |= Enum.Parse<Modalities>(word, ignoreCase: false);
        }

        return inputs;
    }

    private static string FormatInputs(Modalities inputs) => string.Join(' ',
        Enum.GetValues<Modalities>()
            .Where(flag => flag != Modalities.None && inputs.HasFlag(flag))
            .Select(flag => flag.ToString()));

    private static string Required(XElement element, string attribute) =>
        element.Attribute(attribute)?.Value
        ?? throw new InvalidDataException($"<{element.Name.LocalName}> has no {attribute} attribute.");
}
