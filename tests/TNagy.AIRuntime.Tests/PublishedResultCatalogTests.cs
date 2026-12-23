using System.Text.Json;
using TNagy.AIRuntime.Benchmarks;

namespace TNagy.AIRuntime.Tests;

[TestClass]
public class PublishedResultCatalogTests
{
    [TestMethod]
    public void The_bundled_data_loads_with_every_result_of_the_browser_catalog()
    {
        var catalog = PublishedResultCatalog.Load();

        Assert.AreEqual(110, catalog.Models.Count);
        Assert.AreEqual(672, catalog.Models.Sum(model => model.Results.Count));
    }

    [TestMethod]
    public void A_model_is_found_by_its_id_without_case()
    {
        var catalog = PublishedResultCatalog.Load();

        var model = catalog.For("llama-3.2-1b-instruct-q4f32_1-mlc");

        Assert.IsNotNull(model);
        Assert.AreEqual("Llama-3.2-1B-Instruct-q4f32_1-MLC", model.ModelId);
        Assert.AreEqual("IFEval", model.Results[0].Benchmark);
        Assert.AreEqual(56.98, model.Results[0].Score);
    }

    [TestMethod]
    public void An_unknown_model_gives_null()
    {
        Assert.IsNull(PublishedResultCatalog.Load().For("no-such-model"));
    }

    [TestMethod]
    public void A_result_keeps_its_metric_and_setting()
    {
        var json = """{"models":[{"id":"m","source":"s","results":[{"benchmark":"MMLU","score":49.3,"metric":"macro-average accuracy","setting":"5-shot"}]}]}""";

        var result = PublishedResultCatalog.Parse(json).For("m")!.Results[0];

        Assert.AreEqual("macro-average accuracy", result.Metric);
        Assert.AreEqual("5-shot", result.Setting);
    }

    [TestMethod]
    public void A_repeated_model_id_is_rejected()
    {
        var json = """{"models":[{"id":"m","results":[]},{"id":"M","results":[]}]}""";

        Assert.ThrowsExactly<JsonException>(() => PublishedResultCatalog.Parse(json));
    }

    [TestMethod]
    public void A_score_that_is_not_finite_is_rejected()
    {
        var json = """{"models":[{"id":"m","results":[{"benchmark":"MMLU","score":1e400,"metric":"x"}]}]}""";

        Assert.ThrowsExactly<JsonException>(() => PublishedResultCatalog.Parse(json));
    }

    [TestMethod]
    public void A_result_without_a_benchmark_name_is_rejected()
    {
        var json = """{"models":[{"id":"m","results":[{"benchmark":"","score":1,"metric":"x"}]}]}""";

        Assert.ThrowsExactly<JsonException>(() => PublishedResultCatalog.Parse(json));
    }
}
