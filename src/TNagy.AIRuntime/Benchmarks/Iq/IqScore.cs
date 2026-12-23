using System.Text.RegularExpressions;

namespace TNagy.AIRuntime.Benchmarks.Iq;

/// <summary>
/// The IQ estimate of one taker: the correct answers, the ability on the test's scale, the IQ, the percentile among the
/// population the scale assumes, and whether the score sits at the edge of what the test can measure.
/// </summary>
public sealed record IqResult(int Correct, int Total, double Ability, int Iq, double Percentile, bool AtCeiling, bool AtFloor);

/// <summary>
/// Turns right and wrong answers into an IQ. Each item has a difficulty (see <see cref="IqItem.Difficulty"/>); the chance of a
/// correct answer rises with the taker's ability and falls with the difficulty, and never drops below the chance of a lucky
/// guess among five options. The ability that best explains the answers is found by a search over a grid, and it is mapped to
/// the familiar scale: IQ = 100 + 15 × ability. Ability 0 is the average human, so the average human scores 100.
/// </summary>
public static class IqScore
{
    /// <summary>The chance of a correct answer by guessing: one in five options.</summary>
    public const double GuessChance = 0.2;

    /// <summary>The standard deviation of the IQ scale.</summary>
    public const double StandardDeviation = 15;

    /// <summary>The ability range searched, in logits. Ability ±4 maps to IQ 40 and 160, the edges of the scale.</summary>
    public const double Limit = 4;

    private const int GridHalfSteps = 400;
    private const double GridScale = 100;

    /// <summary>The estimate for the answers. <paramref name="correct"/>[i] says whether the taker answered item i correctly.</summary>
    public static IqResult Estimate(IReadOnlyList<IqItem> items, IReadOnlyList<bool> correct)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(correct);
        if (items.Count != correct.Count || items.Count == 0)
        {
            throw new ArgumentException("There must be one answer for each item.", nameof(correct));
        }

        var best = 0.0;
        var bestLikelihood = double.NegativeInfinity;
        for (var step = -GridHalfSteps; step <= GridHalfSteps; step++)
        {
            var ability = step / GridScale;
            var likelihood = LogLikelihood(items, correct, ability);
            if (likelihood > bestLikelihood)
            {
                bestLikelihood = likelihood;
                best = ability;
            }
        }

        var score = Math.Clamp(Math.Round(best, 2), -Limit, Limit);
        var iq = (int)Math.Round(100 + StandardDeviation * score);
        var percentile = Math.Round(100 * NormalCdf(score), 1);
        return new IqResult(correct.Count(right => right), items.Count, score, iq, percentile, score >= Limit, score <= -Limit);
    }

    /// <summary>The IQ as shown: the edge of the test is shown as a bound, because the true value lies beyond it.</summary>
    public static string Shown(IqResult score)
    {
        if (score.AtCeiling)
        {
            return "≥ " + score.Iq;
        }

        return score.AtFloor ? "≤ " + score.Iq : score.Iq.ToString();
    }

    /// <summary>The chance that a taker of the given ability answers an item of the given difficulty correctly.</summary>
    public static double Probability(double ability, double difficulty) =>
        GuessChance + (1 - GuessChance) / (1 + Math.Exp(difficulty - ability));

    private static double LogLikelihood(IReadOnlyList<IqItem> items, IReadOnlyList<bool> correct, double ability)
    {
        var sum = 0.0;
        for (var i = 0; i < items.Count; i++)
        {
            var p = Math.Clamp(Probability(ability, items[i].Difficulty), 1e-9, 1 - 1e-9);
            sum += correct[i] ? Math.Log(p) : Math.Log(1 - p);
        }

        return sum;
    }

    /// <summary>The standard normal distribution function.</summary>
    public static double NormalCdf(double z) => 0.5 * (1 + Erf(z / Math.Sqrt(2)));

    // Abramowitz and Stegun 7.1.26, accurate to about 1.5e-7.
    private static double Erf(double x)
    {
        var sign = x < 0 ? -1 : 1;
        var a = Math.Abs(x);
        var t = 1 / (1 + 0.3275911 * a);
        var poly = ((((1.061405429 * t - 1.453152027) * t + 1.421413741) * t - 0.284496736) * t + 0.254829592) * t;
        return sign * (1 - poly * Math.Exp(-a * a));
    }
}

/// <summary>Reads the option a reply names. A model is asked for one letter, so the leading letter is taken first.</summary>
public static partial class IqAnswer
{
    /// <summary>The index of the option the reply names, or null when the reply names no option of this question.</summary>
    public static int? Parse(string? reply, int optionCount)
    {
        if (string.IsNullOrWhiteSpace(reply))
        {
            return null;
        }

        var match = LeadingLetter().Match(reply);
        if (!match.Success)
        {
            match = AnswerLetter().Match(reply);
        }

        if (!match.Success)
        {
            return null;
        }

        var index = char.ToUpperInvariant(match.Groups[1].Value[0]) - 'A';
        return index >= 0 && index < optionCount ? index : null;
    }

    [GeneratedRegex(@"^[\s*_`(]*([A-E])(?![A-Za-z])")]
    private static partial Regex LeadingLetter();

    [GeneratedRegex(@"\b(?:answer|option)\s*(?:is)?\s*:?\s*[*_`(]*([A-E])\b", RegexOptions.IgnoreCase)]
    private static partial Regex AnswerLetter();
}
