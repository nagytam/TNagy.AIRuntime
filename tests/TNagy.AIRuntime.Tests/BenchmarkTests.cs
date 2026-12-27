using TNagy.AIRuntime.Benchmarks;
using TNagy.AIRuntime.Benchmarks.Iq;

namespace TNagy.AIRuntime.Benchmarks.Tests;

[TestClass]
public class BenchmarkTests
{
    [TestMethod]
    public void A_score_keeps_its_model_version_category_benchmark_and_value()
    {
        var score = ModelBenchmark.Create("qwen3.5", "9B", BenchmarkCategory.Knowledge, BenchmarkName.MmluPro, 82.5);

        Assert.AreEqual("qwen3.5", score.ModelName);
        Assert.AreEqual("9B", score.Version);
        Assert.AreEqual(BenchmarkCategory.Knowledge, score.Category);
        Assert.AreEqual(BenchmarkName.MmluPro, score.Benchmark);
        Assert.AreEqual(82.5, score.Score);
    }

    [TestMethod]
    public void A_percent_score_above_100_is_rejected()
    {
        Assert.ThrowsExactly<ArgumentException>(() =>
            ModelBenchmark.Create("qwen3.5", "9B", BenchmarkCategory.Knowledge, BenchmarkName.MmluPro, 120));
    }

    [TestMethod]
    public void An_IQ_score_is_accepted_above_100()
    {
        var score = ModelBenchmark.Create("athene-v2", "latest", BenchmarkCategory.Intelligence, BenchmarkName.IqTest, 132);

        Assert.AreEqual(132, score.Score);
    }

    [TestMethod]
    public void A_score_that_is_not_a_number_is_rejected()
    {
        Assert.ThrowsExactly<ArgumentException>(() =>
            ModelBenchmark.Create("qwen3.5", "9B", BenchmarkCategory.Knowledge, BenchmarkName.MmluPro, double.NaN));
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("   ")]
    public void An_empty_model_name_is_rejected(string name)
    {
        Assert.ThrowsExactly<ArgumentException>(() =>
            ModelBenchmark.Create(name, "9B", BenchmarkCategory.Knowledge, BenchmarkName.MmluPro, 50));
    }

    [TestMethod]
    public void An_empty_version_is_rejected()
    {
        Assert.ThrowsExactly<ArgumentException>(() =>
            ModelBenchmark.Create("qwen3.5", "", BenchmarkCategory.Knowledge, BenchmarkName.MmluPro, 50));
    }

    [TestMethod]
    public void Benchmarks_have_their_display_name_and_unit()
    {
        Assert.AreEqual("IQ test", BenchmarkName.IqTest.DisplayName());
        Assert.AreEqual("IQ", BenchmarkName.IqTest.Unit());
        Assert.AreEqual("MMLU-Pro", BenchmarkName.MmluPro.DisplayName());
        Assert.AreEqual("%", BenchmarkName.MmluPro.Unit());
    }

    [TestMethod]
    public void An_IQ_result_becomes_an_IQ_score()
    {
        var result = new IqResult(Correct: 227, Total: 250, Ability: 2.1, Iq: 132, Percentile: 98.2, AtCeiling: false, AtFloor: false);

        var score = ModelBenchmark.FromIq("athene-v2", "latest", result, "measured");

        Assert.AreEqual(BenchmarkName.IqTest, score.Benchmark);
        Assert.AreEqual(BenchmarkCategory.Intelligence, score.Category);
        Assert.AreEqual(132, score.Score);
        Assert.AreEqual("measured", score.Source);
    }

    [TestMethod]
    public void The_bundled_catalog_loads_and_holds_the_measured_IQ_results()
    {
        var catalog = BenchmarkCatalog.Load();

        var qwen = catalog.For("qwen3.5:latest").Single(entry => entry.Benchmark == BenchmarkName.IqTest && entry.Version == "latest");
        Assert.AreEqual(113, qwen.Score);
        Assert.AreEqual(10, catalog.Entries.Count(entry => entry.Benchmark == BenchmarkName.IqTest));
        Assert.IsTrue(catalog.Entries.Where(entry => entry.Benchmark == BenchmarkName.IqTest).All(entry => entry.Details!["questions"] == "300"));
    }

    [TestMethod]
    public void The_bundled_catalog_holds_the_models_with_their_size_and_digest()
    {
        var catalog = BenchmarkCatalog.Load();

        var athene = catalog.Models.Single(model => model.Name == "athene-v2:latest");
        Assert.AreEqual("Ollama", athene.Provider);
        Assert.IsTrue(athene.SizeBytes > 40_000_000_000);
        Assert.AreEqual("d14346ed7d55", athene.Digest);
        Assert.AreEqual(8, catalog.Models.Count);
    }

    [TestMethod]
    public void The_bundled_catalog_holds_the_coding_results_with_their_sources()
    {
        var catalog = BenchmarkCatalog.Load();

        var coding = catalog.Entries.Where(entry => entry.Category == BenchmarkCategory.Coding).ToList();
        Assert.AreEqual(11, coding.Count);
        Assert.IsTrue(coding.All(entry => !string.IsNullOrWhiteSpace(entry.Source)));

        var qwen = catalog.For("qwen3.5:9B").Single(entry => entry.Benchmark == BenchmarkName.LiveCodeBenchV6 && entry.Version == "9B");
        Assert.AreEqual(65.6, qwen.Score);
        Assert.AreEqual(BenchmarkCategory.Coding, qwen.Category);
    }

    [TestMethod]
    public void The_coding_benchmarks_have_their_display_names()
    {
        Assert.AreEqual("LiveCodeBench v6", BenchmarkName.LiveCodeBenchV6.DisplayName());
        Assert.AreEqual("HumanEval+", BenchmarkName.HumanEvalPlus.DisplayName());
        Assert.AreEqual("Aider Polyglot", BenchmarkName.AiderPolyglot.DisplayName());
        Assert.AreEqual("%", BenchmarkName.Mbpp.Unit());
    }

    [TestMethod]
    public void The_bundled_catalog_lists_what_could_not_be_measured()
    {
        var catalog = BenchmarkCatalog.Load();

        Assert.IsTrue(catalog.NotMeasured.Any(item => item.Name == "mlx-lm" && item.Reason.Length > 0));
        Assert.IsTrue(catalog.NotMeasured.Any(item => item.Name == "all-minilm:latest"));
    }

    [TestMethod]
    public void The_IQ_results_keep_their_ability_percentile_and_time()
    {
        var catalog = BenchmarkCatalog.Load();

        var qwen = catalog.For("qwen3.5:latest").Single(entry => entry.Benchmark == BenchmarkName.IqTest && entry.Version == "latest");
        Assert.AreEqual("0.84", qwen.Details!["ability"]);
        Assert.AreEqual("80.0", qwen.Details["percentile"]);
        Assert.AreEqual("245", qwen.Details!["correct"]);
        Assert.AreEqual("300", qwen.Details!["questions"]);
    }

    [TestMethod]
    public void The_bundled_catalog_holds_each_published_score_with_its_source()
    {
        var catalog = BenchmarkCatalog.Load();

        foreach (var entry in catalog.Entries.Where(entry => entry.Benchmark != BenchmarkName.IqTest))
        {
            Assert.IsFalse(string.IsNullOrWhiteSpace(entry.Source), $"{entry} has no source");
        }
    }

    [TestMethod]
    public void The_catalog_finds_the_best_score_of_a_benchmark()
    {
        var catalog = BenchmarkCatalog.Load();

        Assert.AreEqual(113, catalog.Best(BenchmarkName.IqTest)!.Score);
        Assert.AreEqual(82.5, catalog.Best(BenchmarkName.MmluPro)!.Score);
    }

    [TestMethod]
    public void A_model_is_found_by_its_name_with_or_without_a_tag()
    {
        var catalog = BenchmarkCatalog.Load();

        Assert.AreEqual(catalog.For("qwen3.5").Count(), catalog.For("qwen3.5:4b").Count());
        Assert.IsTrue(catalog.For("qwen3.5").Any());
    }

    [TestMethod]
    public void Catalog_JSON_with_an_out_of_range_score_is_rejected()
    {
        const string json = """
            { "entries": [ { "modelName": "x", "version": "1", "category": "Knowledge", "benchmark": "MmluPro", "score": 150 } ] }
            """;

        Assert.ThrowsExactly<System.Text.Json.JsonException>(() => BenchmarkCatalog.Parse(json));
    }

    [TestMethod]
    public void Catalog_JSON_round_trips_the_enum_names()
    {
        const string json = """
            { "entries": [ { "modelName": "bespoke-minicheck", "version": "7B", "category": "Factuality", "benchmark": "LlmAggreFact", "score": 77.4, "source": "https://example.com" } ] }
            """;

        var catalog = BenchmarkCatalog.Parse(json);

        var entry = catalog.Entries.Single();
        Assert.AreEqual(BenchmarkName.LlmAggreFact, entry.Benchmark);
        Assert.AreEqual(BenchmarkCategory.Factuality, entry.Category);
        Assert.AreEqual(77.4, entry.Score);
    }
}

[TestClass]
public class IqScoreTests
{
    [TestMethod]
    public void The_IQ_bank_has_300_questions_in_12_areas()
    {
        Assert.AreEqual(300, IqBank.Items.Count);
        Assert.AreEqual(12, IqAreas.Names.Count);
    }

    [TestMethod]
    public void An_item_that_most_humans_answer_is_easier_than_one_few_answer()
    {
        var easy = new IqItem("q", ["a", "b", "c", "d", "e"], 0, 0.9, "Area");
        var hard = new IqItem("q", ["a", "b", "c", "d", "e"], 0, 0.3, "Area");

        Assert.IsTrue(easy.Difficulty < hard.Difficulty);
    }

    [TestMethod]
    public void More_right_answers_give_a_higher_IQ()
    {
        var items = IqBank.Items;
        var none = Enumerable.Repeat(false, items.Count).ToList();
        var half = Enumerable.Range(0, items.Count).Select(index => index % 2 == 0).ToList();
        var all = Enumerable.Repeat(true, items.Count).ToList();

        var low = IqScore.Estimate(items, none).Iq;
        var middle = IqScore.Estimate(items, half).Iq;
        var high = IqScore.Estimate(items, all).Iq;

        Assert.IsTrue(low < middle, $"{low} should be below {middle}");
        Assert.IsTrue(middle < high, $"{middle} should be below {high}");
    }

    [TestMethod]
    public void The_IQ_is_100_plus_15_times_the_ability()
    {
        var items = IqBank.Items;
        var result = IqScore.Estimate(items, Enumerable.Repeat(true, items.Count).ToList());

        Assert.AreEqual((int)Math.Round(100 + 15 * result.Ability), result.Iq);
    }

    [TestMethod]
    [DataRow("B", 5, 1)]
    [DataRow("E", 5, 4)]
    [DataRow("Answer: C", 5, 2)]
    [DataRow("option D is correct", 5, 3)]
    public void A_letter_reply_is_read_as_its_option(string reply, int options, int expected)
    {
        Assert.AreEqual(expected, IqAnswer.Parse(reply, options));
    }

    [TestMethod]
    [DataRow("")]
    [DataRow(null)]
    [DataRow("I am not sure")]
    [DataRow("Z")]
    public void A_reply_without_a_clear_letter_is_not_read(string? reply)
    {
        Assert.IsNull(IqAnswer.Parse(reply, 5));
    }
}
