namespace TNagy.AIRuntime.Catalog;

/// <summary>
/// The browser side of a model release: the runtime that runs it in a web browser, its memory and language data, and its
/// score on the browser's own scale. A release with this record runs in the browser; the score is kept apart from
/// <see cref="AiModel.Intelligence"/>, which is on a different scale.
/// </summary>
/// <param name="Runtime">The browser runtime's id, such as <c>webllm</c>, <c>prompt-api</c> or <c>transformers</c>.</param>
/// <param name="Languages">The languages the model is documented for. An empty list when none are stated.</param>
/// <param name="MemoryMb">The memory the loaded model needs, in MB, as an estimate. Null when the runtime manages the memory itself.</param>
/// <param name="Tuning">What the model is tuned for.</param>
/// <param name="NativeToolSupport">What the runtime documents about its own tool API, or null when none is stated.</param>
/// <param name="Score">
/// The model's score on the browser scale, 0 to 100. When <paramref name="ScoreIsBenchmarked"/> is true it is a published
/// benchmark result; otherwise it is an estimate fitted to the same scale. Null when the model is not scored.
/// </param>
/// <param name="ScoreIsBenchmarked">True when <paramref name="Score"/> is a published benchmark result; false when it is an estimate.</param>
/// <param name="ScoreSource">Where a benchmarked score comes from. Null for an estimate.</param>
/// <param name="LicenseName">The licence of the weights, as the publisher states it, such as <c>Apache-2.0</c>. Null when none is declared.</param>
/// <param name="LicenseUrl">The licence text or model card that states it. Null when none is given.</param>
/// <param name="LicenseRestricted">True when the licence adds use conditions beyond permissive terms.</param>
public sealed record BrowserModel(
    string Runtime,
    IReadOnlyList<string> Languages,
    double? MemoryMb = null,
    ModelTuning Tuning = ModelTuning.Instruct,
    string? NativeToolSupport = null,
    double? Score = null,
    bool ScoreIsBenchmarked = false,
    string? ScoreSource = null,
    string? LicenseName = null,
    Uri? LicenseUrl = null,
    bool LicenseRestricted = false)
;

/// <summary>What a browser model is tuned for.</summary>
public enum ModelTuning
{
    /// <summary>An instruction-tuned chat model that answers directly.</summary>
    Instruct,

    /// <summary>A chat model with a reasoning mode that thinks before it answers.</summary>
    Reasoning,
}
