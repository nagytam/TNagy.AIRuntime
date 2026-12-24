using System.Text;
using System.Xml.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TNagy.AIRuntime.Catalog;

namespace TNagy.AIRuntime.Tests;

[TestClass]
public class ModelCatalogTests
{
    private static readonly ModelCatalog Catalog = new(
        new DateOnly(2026, 1, 1),
        [
            Publisher("Acme", new AiModel("Rocket", "", Modalities.Text | Modalities.Image, 1000, ModelLicense.OpenWeights)),
            Publisher("Globex", new AiModel("Comet", "", Modalities.Text), new AiModel("Meteor", "")),
        ]);

    [TestMethod]
    public void Filter_Default_KeepsEveryModel() =>
        Assert.AreEqual(3, Catalog.Filter(ModelFilter.All).ModelCount);

    [TestMethod]
    [DataRow("comet", "Comet")]
    [DataRow("  ACME ", "Rocket")]
    public void Filter_SearchText_MatchesModelOrPublisherName(string text, string expected) =>
        Assert.AreEqual(expected, OnlyModel(new ModelFilter(text)));

    [TestMethod]
    public void Filter_RequiredInput_LeavesOutModelsThatDoNotStateIt() =>
        Assert.AreEqual("Rocket", OnlyModel(new ModelFilter(RequiredInputs: Modalities.Image)));

    [TestMethod]
    public void Filter_OpenWeightsOnly_KeepsOpenModels() =>
        Assert.AreEqual("Rocket", OnlyModel(new ModelFilter(OpenWeightsOnly: true)));

    [TestMethod]
    public void Filter_NoMatch_LeavesOutEveryPublisher() =>
        Assert.IsEmpty(Catalog.Filter(new ModelFilter("nothing")).Publishers);

    [TestMethod]
    [DataRow(0)]
    [DataRow(-1)]
    public void AiModel_ContextWindowBelowOne_IsRejected(int tokens) =>
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new AiModel("x", "", contextWindowTokens: tokens));

    [TestMethod]
    public void AiModel_BlankName_IsRejected() =>
        Assert.ThrowsExactly<ArgumentException>(() => new AiModel(" ", ""));

    [TestMethod]
    public void Read_ReleaseDateAndBenchmarks_AreKept()
    {
        var catalog = Read("""
            <modelCatalog asOf="2026-12-14">
              <publisher name="Anthropic" source="https://example.com/">
                <model id="anthropic/claude-opus-5.5" name="Claude Opus 5.5" description="Flagship." inputs="Text Image" license="Proprietary" contextWindowTokens="1000000" releaseDate="2026-09-22">
                  <benchmark name="Coding" score="72.5" />
                </model>
              </publisher>
            </modelCatalog>
            """);

        var model = catalog.Publishers.Single().Models.Single();
        Assert.AreEqual(new DateOnly(2026, 9, 22), model.ReleaseDate);
        Assert.AreEqual(Modalities.Text | Modalities.Image, model.Inputs);
        Assert.AreEqual(ModelLicense.Proprietary, model.License);
        Assert.AreEqual(1_000_000, model.ContextWindowTokens);
        Assert.AreEqual(72.5, model.Benchmarks.Single().Score);
    }

    [TestMethod]
    public void Read_MissingOptionalAttributes_AreNotStated()
    {
        var model = Read("""
            <modelCatalog asOf="2026-12-14">
              <publisher name="Meta" source="https://example.com/">
                <model id="m" name="M" />
              </publisher>
            </modelCatalog>
            """).Publishers.Single().Models.Single();

        Assert.IsNull(model.ReleaseDate);
        Assert.IsNull(model.ContextWindowTokens);
        Assert.AreEqual(Modalities.None, model.Inputs);
        Assert.AreEqual(ModelLicense.NotStated, model.License);
        Assert.IsEmpty(model.Benchmarks);
    }

    [TestMethod]
    public void Read_WrongRoot_IsRejected() =>
        Assert.ThrowsExactly<InvalidDataException>(() => Read("<other asOf=\"2026-12-14\" />"));

    [TestMethod]
    public void Read_UnknownLicense_IsRejected() =>
        Assert.ThrowsExactly<InvalidDataException>(() => Read("""
            <modelCatalog asOf="2026-12-14"><publisher name="p" source="https://example.com/">
              <model id="m" name="M" license="Maybe" />
            </publisher></modelCatalog>
            """));

    [TestMethod]
    public void WriteThenRead_KeepsEveryField()
    {
        var original = new ModelCatalog(new DateOnly(2026, 12, 14),
        [
            new Publisher("Google", new Uri("https://example.com/"),
            [
                new AiModel("Gemma 4 31B", "Open model.", Modalities.Text | Modalities.Video, 256_000, ModelLicense.OpenWeights,
                    new DateOnly(2026, 4, 2), [new BenchmarkScore("Reasoning", 88.25)], id: "google/gemma-4-31b-it"),
            ]),
        ]);
        using var buffer = new MemoryStream();

        ModelCatalogXml.Write(original, buffer);
        buffer.Position = 0;
        var copy = ModelCatalogXml.Read(buffer).Publishers.Single().Models.Single();

        var model = original.Publishers.Single().Models.Single();
        Assert.AreEqual(model.Id, copy.Id);
        Assert.AreEqual(model.Name, copy.Name);
        Assert.AreEqual(model.Inputs, copy.Inputs);
        Assert.AreEqual(model.ContextWindowTokens, copy.ContextWindowTokens);
        Assert.AreEqual(model.License, copy.License);
        Assert.AreEqual(model.ReleaseDate, copy.ReleaseDate);
        Assert.AreEqual(88.25, copy.Benchmarks.Single().Score);
    }

    [TestMethod]
    public void Write_then_Read_keeps_the_price_output_limit_cutoff_and_capabilities()
    {
        var details = new ModelDetails(InputPricePerMillion: 8, OutputPricePerMillion: 40.5, MaxOutputTokens: 128000,
            KnowledgeCutoff: new DateOnly(2025, 1, 31), SupportsTools: true, SupportsReasoning: false, ParametersBillions: 117.5);
        var model = new AiModel("Model", "Description", details: details, id: "vendor/model");
        var catalog = new ModelCatalog(new DateOnly(2026, 12, 17), [new Publisher("Vendor", new Uri("https://example.com"), [model])]);
        using var stream = new MemoryStream();

        ModelCatalogXml.Write(catalog, stream);
        stream.Position = 0;
        var read = ModelCatalogXml.Read(stream).Publishers.Single().Models.Single().Details;

        Assert.AreEqual(details, read);
    }

    [TestMethod]
    public void Bundled_Catalog_LoadsWithUniqueModelsAndHttpsSources()
    {
        var catalog = BundledModelCatalog.Load();
        var publishers = catalog.Publishers.Select(publisher => publisher.Name).ToList();
        var ids = catalog.Publishers.SelectMany(publisher => publisher.Models).Select(model => model.Id).ToList();

        CollectionAssert.AllItemsAreUnique(publishers);
        CollectionAssert.AllItemsAreUnique(ids);
        Assert.IsTrue(catalog.Publishers.All(publisher => publisher.Source.Scheme == Uri.UriSchemeHttps));
    }

    [TestMethod]
    public void Bundled_Catalog_DescriptionsArePlainAndComplete()
    {
        foreach (var model in BundledModelCatalog.Load().Publishers.SelectMany(publisher => publisher.Models))
        {
            Assert.IsFalse(model.Description.Contains("]("), $"{model.Id} has a markdown link in its description.");
            Assert.IsFalse(model.Description.Contains('`'), $"{model.Id} has a code span in its description.");
            Assert.IsFalse(model.Description.TrimEnd().EndsWith("...", StringComparison.Ordinal), $"{model.Id} has a truncated description.");
        }
    }

    [TestMethod]
    public void Bundled_Catalog_StatesOnlyAttributesTheReaderKnows()
    {
        // The reader ignores unknown attributes, so a misspelt one would silently lose its value.
        var known = new HashSet<string>(StringComparer.Ordinal)
        {
            "id", "name", "description", "inputs", "license", "contextWindowTokens", "releaseDate", "intelligence",
            "inputPricePerMillion", "outputPricePerMillion", "maxOutputTokens", "knowledgeCutoff",
            "supportsTools", "supportsReasoning", "parametersBillions",
        };
        using var stream = typeof(BundledModelCatalog).Assembly.GetManifestResourceStream("TNagy.AIRuntime.Catalog.Data.models.xml")
            ?? throw new InvalidOperationException("The models.xml resource is missing.");

        var unknown = XDocument.Load(stream).Descendants("model")
            .SelectMany(model => model.Attributes())
            .Select(attribute => attribute.Name.LocalName)
            .Where(name => !known.Contains(name))
            .Distinct()
            .ToList();

        Assert.IsEmpty(unknown);
    }

    private static Publisher Publisher(string name, params AiModel[] models) =>
        new(name, new Uri("https://example.com/"), models);

    private static string OnlyModel(ModelFilter filter) =>
        Catalog.Filter(filter).Publishers.Single().Models.Single().Name;

    private static ModelCatalog Read(string xml) => ModelCatalogXml.Read(new MemoryStream(Encoding.UTF8.GetBytes(xml)));
}
