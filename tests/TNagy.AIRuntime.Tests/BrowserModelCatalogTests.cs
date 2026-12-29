using Microsoft.VisualStudio.TestTools.UnitTesting;
using TNagy.AIRuntime.Catalog;

namespace TNagy.AIRuntime.Tests;

[TestClass]
public class BrowserModelCatalogTests
{
    [TestMethod]
    public void Bundled_ContainsBrowserModelsWithTheirRuntime()
    {
        var browser = BundledModelCatalog.Load().Publishers.SelectMany(publisher => publisher.Models)
            .Where(model => model.Browser is not null).ToList();

        Assert.IsTrue(browser.Count >= 170, $"Expected the browser models, found {browser.Count}.");
        Assert.IsTrue(browser.All(model => !string.IsNullOrWhiteSpace(model.Browser!.Runtime)));
        Assert.IsTrue(browser.Any(model => model.Id == "gemini-nano" && model.Browser!.Runtime == "prompt-api"));
    }

    [TestMethod]
    public void Bundled_BrowserScoresAreKeptApartFromIntelligence()
    {
        var browser = BundledModelCatalog.Load().Publishers.SelectMany(publisher => publisher.Models)
            .Where(model => model.Browser is not null).ToList();

        Assert.IsTrue(browser.All(model => model.Intelligence is null));
        var llama = browser.Single(model => model.Id == "Llama-3.2-1B-Instruct-q4f16_1-MLC");
        Assert.AreEqual(14.44, llama.Browser!.Score!.Value, 0.001);
        Assert.IsTrue(llama.Browser.ScoreIsBenchmarked);
        Assert.AreEqual(ModelTuning.Instruct, llama.Browser.Tuning);
        CollectionAssert.AreEqual(new[] { "English", "German", "French", "Italian", "Portuguese", "Hindi", "Spanish", "Thai" }, llama.Browser.Languages.ToArray());
    }

    [TestMethod]
    public void XmlRoundTrip_KeepsTheBrowserRecord()
    {
        var model = new AiModel(
            name: "Test Model",
            description: "A test model.",
            inputs: Modalities.Text,
            contextWindowTokens: 4096,
            license: ModelLicense.OpenWeights,
            id: "test/model-q4",
            details: new ModelDetails(ParametersBillions: 1.5),
            browser: new BrowserModel(
                Runtime: "webllm",
                Languages: ["English", "Chinese"],
                MemoryMb: 1629.75,
                Tuning: ModelTuning.Reasoning,
                NativeToolSupport: "Not documented",
                Score: 18.43,
                ScoreIsBenchmarked: true,
                ScoreSource: "Open LLM Leaderboard v2",
                LicenseName: "Apache-2.0",
                LicenseUrl: new Uri("https://www.apache.org/licenses/LICENSE-2.0"),
                LicenseRestricted: false));
        var catalog = new ModelCatalog(new DateOnly(2026, 12, 29), [new Publisher("Test", new Uri("https://example.com"), [model])]);

        using var stream = new MemoryStream();
        ModelCatalogXml.Write(catalog, stream);
        stream.Position = 0;
        var read = ModelCatalogXml.Read(stream).Publishers.Single().Models.Single();

        Assert.IsNotNull(read.Browser);
        Assert.AreEqual("webllm", read.Browser.Runtime);
        CollectionAssert.AreEqual(new[] { "English", "Chinese" }, read.Browser.Languages.ToArray());
        Assert.AreEqual(1629.75, read.Browser.MemoryMb!.Value, 0.001);
        Assert.AreEqual(ModelTuning.Reasoning, read.Browser.Tuning);
        Assert.AreEqual(18.43, read.Browser.Score!.Value, 0.001);
        Assert.IsTrue(read.Browser.ScoreIsBenchmarked);
        Assert.AreEqual("Apache-2.0", read.Browser.LicenseName);
        Assert.AreEqual("https://www.apache.org/licenses/LICENSE-2.0", read.Browser.LicenseUrl!.AbsoluteUri);
    }

    [TestMethod]
    public void XmlRoundTrip_ReleaseWithoutBrowserHasNoBrowserRecord()
    {
        var model = new AiModel("Cloud Model", "A hosted model.", id: "cloud/model");
        var catalog = new ModelCatalog(new DateOnly(2026, 12, 29), [new Publisher("Test", new Uri("https://example.com"), [model])]);

        using var stream = new MemoryStream();
        ModelCatalogXml.Write(catalog, stream);
        stream.Position = 0;

        Assert.IsNull(ModelCatalogXml.Read(stream).Publishers.Single().Models.Single().Browser);
    }
}
