namespace TNagy.AIRuntime.Benchmarks.Iq;

/// <summary>
/// One question of the IQ test: five options, exactly one correct. <see cref="Answer"/> is the index of the correct option.
/// <see cref="HumanAccuracy"/> is the estimated share of average human test takers who answer the item correctly. It is an
/// estimate made when the bank was written, not a value measured on a population. <see cref="Area"/> is the kind of reasoning
/// or knowledge the question tests; the area profile groups the answers by it.
/// </summary>
public sealed record IqItem(string Question, IReadOnlyList<string> Options, int Answer, double HumanAccuracy, string Area)
{
    /// <summary>
    /// The item's place on the test's scale, in logits: 0 is the average human, and a higher value is harder. It is the
    /// difficulty at which an average human (ability 0) has the estimated <see cref="HumanAccuracy"/> of a correct answer.
    /// </summary>
    public double Difficulty => Math.Log(0.8 / (HumanAccuracy - IqScore.GuessChance) - 1);
}

/// <summary>The score of one taker on one area: the correct answers and the questions of that area.</summary>
public sealed record IqAreaScore(string Area, int Correct, int Total)
{
    /// <summary>The share of the area's questions answered right, from 0 to 100.</summary>
    public double Percent => Total == 0 ? 0 : 100.0 * Correct / Total;
}

/// <summary>
/// The area profile: the answers grouped by the area each question tests, in the order the areas first appear in the bank.
/// </summary>
public static class IqAreas
{
    /// <summary>The area names, in the order the bank lists them.</summary>
    public static IReadOnlyList<string> Names { get; } = IqBank.Items.Select(item => item.Area).Distinct().ToList();

    /// <summary>The score in each area, for the answers given to the items.</summary>
    public static IReadOnlyList<IqAreaScore> Profile(IReadOnlyList<IqItem> items, IReadOnlyList<bool> correct)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(correct);
        if (items.Count != correct.Count)
        {
            throw new ArgumentException("There must be one answer for each item.", nameof(correct));
        }

        return Names.Select(name =>
        {
            var indexes = Enumerable.Range(0, items.Count).Where(i => items[i].Area == name).ToList();
            return new IqAreaScore(name, indexes.Count(i => correct[i]), indexes.Count);
        }).ToList();
    }
}
