using TNagy.AIRuntime.Benchmarks.Iq;

namespace TNagy.AIRuntime.Benchmarks.Tests;

[TestClass]
public class IqTests
{
    [TestMethod]
    public void The_bank_has_300_questions_of_five_distinct_options_and_one_correct_answer()
    {
        Assert.AreEqual(300, IqBank.Items.Count);
        foreach (var item in IqBank.Items)
        {
            Assert.AreEqual(5, item.Options.Count, item.Question);
            Assert.AreEqual(5, item.Options.Distinct().Count(), item.Question);
            Assert.IsTrue(item.Answer is >= 0 and < 5, item.Question);
        }
    }

    [TestMethod]
    public void The_bank_has_twelve_areas_of_25_questions_each()
    {
        Assert.AreEqual(12, IqAreas.Names.Count);
        StringAssert.Contains(string.Join("|", IqAreas.Names), "Spatial and physical reasoning");
        StringAssert.Contains(string.Join("|", IqAreas.Names), "Social reasoning and practical common sense");
        foreach (var area in IqAreas.Names)
        {
            Assert.AreEqual(25, IqBank.Items.Count(item => item.Area == area), area);
        }
    }

    [TestMethod]
    public void Every_question_has_a_human_accuracy_between_chance_and_certainty()
    {
        foreach (var item in IqBank.Items)
        {
            Assert.IsTrue(item.HumanAccuracy > IqScore.GuessChance && item.HumanAccuracy < 1, item.Question);
        }
    }

    [TestMethod]
    public void Every_question_has_a_difficulty_within_the_scale_of_the_test()
    {
        foreach (var item in IqBank.Items)
        {
            Assert.IsTrue(double.IsFinite(item.Difficulty), item.Question);
            Assert.IsTrue(item.Difficulty is >= -IqScore.Limit and <= IqScore.Limit, item.Question);
        }
    }

    [TestMethod]
    public void An_item_that_the_average_human_answers_correctly_60_percent_of_the_time_has_difficulty_zero()
    {
        var item = new IqItem("Q", ["a", "b", "c", "d", "e"], 0, 0.6, "Area");

        // At ability 0 the chance of a correct answer is the item's estimated human accuracy, so the item sits at zero.
        Assert.AreEqual(0, item.Difficulty, 1e-9);
        Assert.AreEqual(0.6, IqScore.Probability(0, item.Difficulty), 1e-9);
    }

    [TestMethod]
    [DataRow("C", 2)]
    [DataRow("C) 32", 2)]
    [DataRow("**B**", 1)]
    [DataRow("B", 1)]
    [DataRow("Answer: D", 3)]
    [DataRow("The answer is E.", 4)]
    [DataRow("The correct answer is **C**.", 2)]
    [DataRow("I cannot tell", -1)]
    [DataRow("Z", -1)]
    [DataRow("", -1)]
    public void The_letter_named_in_a_reply_is_read(string reply, int expected)
    {
        var index = IqAnswer.Parse(reply, 5);
        Assert.AreEqual(expected < 0 ? null : (int?)expected, index);
    }

    [TestMethod]
    public void A_letter_beyond_the_options_is_not_an_answer()
    {
        Assert.IsNull(IqAnswer.Parse("E", 4));
    }

    [TestMethod]
    public void All_right_is_the_top_of_the_scale_and_all_wrong_is_the_bottom()
    {
        var all = Enumerable.Repeat(true, IqBank.Items.Count).ToList();
        var none = Enumerable.Repeat(false, IqBank.Items.Count).ToList();

        var top = IqScore.Estimate(IqBank.Items, all);
        var bottom = IqScore.Estimate(IqBank.Items, none);

        Assert.AreEqual(160, top.Iq);
        Assert.IsTrue(top.AtCeiling);
        Assert.AreEqual("≥ 160", IqScore.Shown(top));
        Assert.AreEqual(40, bottom.Iq);
        Assert.IsTrue(bottom.AtFloor);
        Assert.AreEqual("≤ 40", IqScore.Shown(bottom));
        Assert.AreEqual(IqBank.Items.Count, top.Correct);
        Assert.AreEqual(0, bottom.Correct);
    }

    [TestMethod]
    public void Each_correct_answer_never_lowers_the_score()
    {
        var ordered = IqBank.Items.Select((item, index) => (item, index)).OrderBy(pair => pair.item.Difficulty).ToList();
        var previous = int.MinValue;
        for (var right = 0; right <= IqBank.Items.Count; right++)
        {
            var marks = new bool[IqBank.Items.Count];
            foreach (var pair in ordered.Take(right))
            {
                marks[pair.index] = true;
            }

            var iq = IqScore.Estimate(IqBank.Items, marks).Iq;
            Assert.IsTrue(iq >= previous, $"IQ fell from {previous} to {iq} at {right} correct");
            previous = iq;
        }
    }

    [TestMethod]
    public void An_average_taker_scores_near_the_middle_of_the_scale()
    {
        // Gets as many right as an average human is expected to (the sum of the estimated human accuracies), taking the
        // easiest items first. The count is the average human's expected count, so the score should sit near 100.
        var expected = (int)Math.Round(IqBank.Items.Sum(item => item.HumanAccuracy));
        var easiest = IqBank.Items
            .Select((item, index) => (item, index))
            .OrderBy(pair => pair.item.Difficulty)
            .Take(expected)
            .Select(pair => pair.index)
            .ToHashSet();
        var marks = IqBank.Items.Select((_, index) => easiest.Contains(index)).ToList();

        var score = IqScore.Estimate(IqBank.Items, marks);

        Assert.IsTrue(score.Iq is >= 90 and <= 115, $"IQ was {score.Iq}");
        Assert.IsTrue(score.Percentile is > 25 and < 75, $"percentile was {score.Percentile}");
    }

    [TestMethod]
    public void The_normal_distribution_is_correct_at_its_centre_and_tail()
    {
        Assert.AreEqual(0.5, IqScore.NormalCdf(0), 1e-6);
        Assert.AreEqual(0.8413, IqScore.NormalCdf(1), 1e-4);
        Assert.AreEqual(0.0228, IqScore.NormalCdf(-2), 1e-4);
    }

    [TestMethod]
    public void Scoring_rejects_answers_that_do_not_match_the_items()
    {
        Assert.ThrowsExactly<ArgumentException>(() => IqScore.Estimate(IqBank.Items, [true]));
        Assert.ThrowsExactly<ArgumentException>(() => IqScore.Estimate([], []));
    }

    [TestMethod]
    public void The_question_is_numbered_lettered_and_asks_for_one_letter()
    {
        var text = IqRunner.Question(0);

        Assert.IsTrue(text.StartsWith($"Question 1 of {IqBank.Items.Count}.\n", StringComparison.Ordinal));
        Assert.IsTrue(text.Contains("\nA) " + IqBank.Items[0].Options[0] + "\n", StringComparison.Ordinal));
        Assert.IsTrue(text.EndsWith("Answer with the letter of the correct option.", StringComparison.Ordinal));
    }

    [TestMethod]
    public void The_system_prompt_asks_for_one_letter_and_nothing_else()
    {
        StringAssert.Contains(IqRunner.SystemPrompt, "letter");
        StringAssert.Contains(IqRunner.SystemPrompt, "nothing else");
    }

    [TestMethod]
    public void The_area_profile_counts_each_area_from_its_own_questions()
    {
        var items = IqBank.Items;
        var correct = items.Select((_, index) => index % 2 == 0).ToList();

        var profile = IqAreas.Profile(items, correct);

        Assert.AreEqual(IqAreas.Names.Count, profile.Count);
        Assert.AreEqual(items.Count, profile.Sum(area => area.Total));
        Assert.AreEqual(correct.Count(right => right), profile.Sum(area => area.Correct));
        foreach (var area in profile)
        {
            Assert.AreEqual(IqBank.Items.Count(item => item.Area == area.Area), area.Total, area.Area);
        }
    }

    [TestMethod]
    public void The_area_profile_rejects_an_answer_count_that_differs_from_the_items()
    {
        Assert.ThrowsExactly<ArgumentException>(() => IqAreas.Profile(IqBank.Items, [true]));
    }
}
