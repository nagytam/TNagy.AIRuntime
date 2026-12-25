using TNagy.AIRuntime.Benchmarks.Iq;

namespace TNagy.AIRuntime.Benchmarks;

/// <summary>What a benchmark measures.</summary>
public enum BenchmarkCategory
{
    /// <summary>General reasoning scored as an IQ.</summary>
    Intelligence,

    /// <summary>Knowledge across many subjects.</summary>
    Knowledge,

    /// <summary>Hard reasoning questions in science.</summary>
    Reasoning,

    /// <summary>Whether a statement is supported by a source text.</summary>
    Factuality,

    /// <summary>Quality of text embeddings for search and similarity.</summary>
    Retrieval,

    /// <summary>Writing code that passes tests: function completion, competitive programming and multi-language generation.</summary>
    Coding,
}

/// <summary>The benchmarks this library knows about.</summary>
public enum BenchmarkName
{
    /// <summary>The 300-question IQ test in this library (100 = average estimated human).</summary>
    IqTest,

    /// <summary>MMLU-Pro: harder multiple-choice knowledge questions, percent correct.</summary>
    MmluPro,

    /// <summary>MMLU-Redux: a cleaned multiple-choice knowledge benchmark, percent correct.</summary>
    MmluRedux,

    /// <summary>GPQA Diamond: expert-written science questions, percent correct.</summary>
    GpqaDiamond,

    /// <summary>SuperGPQA: science questions across many fields, percent correct.</summary>
    SuperGpqa,

    /// <summary>LLM-AggreFact: balanced accuracy at spotting unsupported claims, averaged over datasets.</summary>
    LlmAggreFact,

    /// <summary>MTEB mean over the embedding tasks.</summary>
    MtebMean,

    /// <summary>LiveCodeBench v6: recent competitive-programming problems, percent solved.</summary>
    LiveCodeBenchV6,

    /// <summary>OJBench: online-judge programming problems, percent solved.</summary>
    OjBench,

    /// <summary>HumanEval: Python function completion from docstrings, percent passing the tests.</summary>
    HumanEval,

    /// <summary>HumanEval+: HumanEval with more test cases (EvalPlus), percent passing.</summary>
    HumanEvalPlus,

    /// <summary>MBPP: short Python tasks from text descriptions, percent passing the tests.</summary>
    Mbpp,

    /// <summary>MBPP+: MBPP with more test cases (EvalPlus), percent passing.</summary>
    MbppPlus,

    /// <summary>MultiPL-E: HumanEval-style tasks translated into many languages, percent passing (average over languages).</summary>
    MultiPlE,

    /// <summary>Aider Polyglot: code edits in several languages that must pass the repository's tests, percent solved.</summary>
    AiderPolyglot,
}

/// <summary>Display name, unit and the range a valid score can take, for each benchmark.</summary>
public static class BenchmarkInfo
{
    /// <summary>The name a person reads for this benchmark.</summary>
    public static string DisplayName(this BenchmarkName name) => name switch
    {
        BenchmarkName.IqTest => "IQ test",
        BenchmarkName.MmluPro => "MMLU-Pro",
        BenchmarkName.MmluRedux => "MMLU-Redux",
        BenchmarkName.GpqaDiamond => "GPQA Diamond",
        BenchmarkName.SuperGpqa => "SuperGPQA",
        BenchmarkName.LlmAggreFact => "LLM-AggreFact",
        BenchmarkName.MtebMean => "MTEB mean",
        BenchmarkName.LiveCodeBenchV6 => "LiveCodeBench v6",
        BenchmarkName.OjBench => "OJBench",
        BenchmarkName.HumanEval => "HumanEval",
        BenchmarkName.HumanEvalPlus => "HumanEval+",
        BenchmarkName.Mbpp => "MBPP",
        BenchmarkName.MbppPlus => "MBPP+",
        BenchmarkName.MultiPlE => "MultiPL-E",
        BenchmarkName.AiderPolyglot => "Aider Polyglot",
        _ => name.ToString(),
    };

    /// <summary>The unit the score is in: "IQ" or "%".</summary>
    public static string Unit(this BenchmarkName name) => name == BenchmarkName.IqTest ? "IQ" : "%";

    /// <summary>The lowest and highest score that is possible for this benchmark.</summary>
    public static (double Min, double Max) Range(this BenchmarkName name) => name == BenchmarkName.IqTest ? (0, 200) : (0, 100);
}

/// <summary>
/// One score: a model, its version, the benchmark category and benchmark, and the score. <see cref="Source"/> says where the score
/// comes from, <see cref="Note"/> says how it was measured when that matters, and <see cref="Details"/> holds extra measurements
/// such as the ability or the time taken.
/// </summary>
public sealed record ModelBenchmark(
    string ModelName,
    string Version,
    BenchmarkCategory Category,
    BenchmarkName Benchmark,
    double Score,
    string? Source = null,
    string? Note = null,
    IReadOnlyDictionary<string, string>? Details = null)
{
    /// <summary>Creates a score, checking that the names are set and the score is inside the benchmark's range.</summary>
    /// <exception cref="ArgumentException">A name is empty, or the score is outside the benchmark's range or not a number.</exception>
    public static ModelBenchmark Create(
        string modelName,
        string version,
        BenchmarkCategory category,
        BenchmarkName benchmark,
        double score,
        string? source = null,
        string? note = null,
        IReadOnlyDictionary<string, string>? details = null)
    {
        if (string.IsNullOrWhiteSpace(modelName))
        {
            throw new ArgumentException("The model name is empty.", nameof(modelName));
        }

        if (string.IsNullOrWhiteSpace(version))
        {
            throw new ArgumentException("The version is empty.", nameof(version));
        }

        if (double.IsNaN(score) || double.IsInfinity(score))
        {
            throw new ArgumentException("The score is not a number.", nameof(score));
        }

        var (min, max) = benchmark.Range();
        if (score < min || score > max)
        {
            throw new ArgumentException($"{benchmark.DisplayName()} scores are {min} to {max}; {score} is outside that range.", nameof(score));
        }

        return new ModelBenchmark(modelName, version, category, benchmark, score, source, note, details);
    }

    /// <summary>The IQ test result of a model, as a score.</summary>
    public static ModelBenchmark FromIq(string modelName, string version, IqResult result, string? source = null, string? note = null) =>
        Create(modelName, version, BenchmarkCategory.Intelligence, BenchmarkName.IqTest, result.Iq, source, note);

    /// <inheritdoc />
    public override string ToString() => $"{ModelName}:{Version} {Benchmark.DisplayName()} {Score} {Benchmark.Unit()}";
}
