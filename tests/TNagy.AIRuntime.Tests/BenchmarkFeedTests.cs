using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TNagy.AIRuntime.Catalog;

namespace TNagy.AIRuntime.Tests;

[TestClass]
public class BenchmarkFeedTests
{
    private static Stream Xml(string body) => new MemoryStream(Encoding.UTF8.GetBytes(body));

    private static ModelCatalog OneRelease() => new(
        new DateOnly(2026, 12, 14),
        [new Catalog.Publisher("A", new Uri("https://example.com"), [new AiModel("M", "d", id: "a/m")])]);

    [TestMethod]
    public void Every_score_keeps_its_source_name_url_and_date()
    {
        var entries = BenchmarkFeed.Read(Xml("""
            <benchmarkFeed>
              <score model="a/m" benchmark="B" value="70" source="Board" sourceUrl="https://example.com/board" asOf="2026-11-22" />
            </benchmarkFeed>
            """));

        var score = entries.Single().Score;
        Assert.AreEqual("Board", score.Source);
        Assert.AreEqual(new Uri("https://example.com/board"), score.SourceUrl);
        Assert.AreEqual(new DateOnly(2026, 11, 22), score.AsOf);
    }

    [TestMethod]
    public void A_score_without_a_date_has_no_date()
    {
        var entries = BenchmarkFeed.Read(Xml("""<benchmarkFeed><score model="a/m" benchmark="B" value="1" source="S" /></benchmarkFeed>"""));

        Assert.IsNull(entries.Single().Score.AsOf);
    }

    [TestMethod]
    public void Apply_adds_the_scores_to_the_named_release()
    {
        var entries = BenchmarkFeed.Read(Xml("""<benchmarkFeed><score model="a/m" benchmark="B" value="70" source="S" /></benchmarkFeed>"""));

        var model = BenchmarkFeed.Apply(OneRelease(), entries).Publishers.Single().Models.Single();

        Assert.AreEqual(70, model.Benchmarks.Single().Score);
    }

    [TestMethod]
    public void A_feed_entry_for_an_unknown_release_is_an_error()
    {
        var entries = BenchmarkFeed.Read(Xml("""<benchmarkFeed><score model="x/unknown" benchmark="B" value="1" source="S" /></benchmarkFeed>"""));

        Assert.ThrowsExactly<InvalidDataException>(() => BenchmarkFeed.Apply(OneRelease(), entries));
    }

    [TestMethod]
    public void The_bundled_feed_adds_its_scores_to_the_bundled_releases()
    {
        // The feed holds 13 Arena ratings, 21 Artificial Analysis scores, 8 Terminal-Bench 4.1 scores, 3 SWE-bench Pro scores,
        // 1 SWE-bench Verified score and 1 IQ test score.
        var scores = BundledModelCatalog.Load().Publishers.SelectMany(publisher => publisher.Models).SelectMany(model => model.Benchmarks).ToList();

        Assert.AreEqual(47, scores.Count);
        Assert.IsTrue(scores.All(score => score.Source is not null));
    }

    [TestMethod]
    public void The_intelligence_index_score_sets_the_intelligence_of_the_release()
    {
        var entries = BenchmarkFeed.Read(Xml("""<benchmarkFeed><score model="a/m" benchmark="Artificial Analysis Intelligence Index" value="65" source="S" /></benchmarkFeed>"""));

        var model = BenchmarkFeed.Apply(OneRelease(), entries).Publishers.Single().Models.Single();

        Assert.AreEqual(65, model.Intelligence);
    }

    [TestMethod]
    public void Other_benchmarks_do_not_set_the_intelligence()
    {
        var entries = BenchmarkFeed.Read(Xml("""<benchmarkFeed><score model="a/m" benchmark="Arena text rating" value="1500" source="S" /></benchmarkFeed>"""));

        var model = BenchmarkFeed.Apply(OneRelease(), entries).Publishers.Single().Models.Single();

        Assert.IsNull(model.Intelligence);
    }
}
