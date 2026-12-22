namespace TNagy.AIRuntime;

/// <summary>
/// Limits shared by all providers of one <see cref="LocalAIRuntime"/>. The limit is on the sum over every provider, so two
/// platforms cannot each use the whole machine.
/// </summary>
public sealed class ResourceLimits
{
    /// <summary>
    /// Upper bound on the memory of all models loaded at once through the runtime, summed across providers. A model is
    /// charged its file size (for Ollama, the size Ollama reports), and loads that would exceed the bound fail with
    /// <see cref="InsufficientModelMemoryException"/>. Null means no limit.
    /// </summary>
    public long? MaxModelMemoryBytes { get; set; }
}

/// <summary>Memory that the models loaded through a runtime hold, summed across providers, against the limit.</summary>
/// <param name="CommittedBytes">Sum of the charges of loaded and loading models.</param>
/// <param name="LimitBytes">The limit from <see cref="ResourceLimits.MaxModelMemoryBytes"/>, or null.</param>
/// <param name="Models">Each model with its charge.</param>
public sealed record ModelMemoryUsage(long CommittedBytes, long? LimitBytes, IReadOnlyList<ModelMemoryEntry> Models);

/// <summary>One model in <see cref="ModelMemoryUsage"/>.</summary>
/// <param name="Provider">Id of the provider that runs the model.</param>
/// <param name="Model">Model name as the provider knows it.</param>
/// <param name="Bytes">The charge against the limit.</param>
/// <param name="Loading">True while the model is still loading.</param>
/// <param name="ExpiresAt">When the platform unloads the model by itself, when it reports it.</param>
public sealed record ModelMemoryEntry(string Provider, string Model, long Bytes, bool Loading, DateTimeOffset? ExpiresAt);
