namespace TNagy.AIRuntime;

/// <summary>A model offered by a platform.</summary>
/// <param name="Name">The name to pass to the provider, for example "llama3.2:latest" or a GGUF file name.</param>
/// <param name="SizeBytes">Size of the model files on disk, or 0 when unknown.</param>
/// <param name="ModifiedAt">When the model was last changed, when the platform reports it.</param>
/// <param name="Digest">Content digest, when the platform reports one.</param>
/// <param name="Family">Model family, for example "llama", when the platform reports it.</param>
/// <param name="ParameterSize">Parameter count as text, for example "8B".</param>
/// <param name="Quantization">Quantization level, for example "Q4_K_M".</param>
public sealed record LocalModelInfo(
    string Name,
    long SizeBytes,
    DateTimeOffset? ModifiedAt,
    string? Digest,
    string? Family,
    string? ParameterSize,
    string? Quantization);

/// <summary>Progress of a model download. <see cref="Fraction"/> is null when the size is unknown.</summary>
/// <param name="Status">The platform's status text, for example "pulling" or "success".</param>
/// <param name="Total">Bytes to download in total, when known.</param>
/// <param name="Completed">Bytes downloaded so far, when known.</param>
public sealed record PullProgress(string Status, long? Total, long? Completed)
{
    /// <summary>Completed bytes as a share of the total, from 0 to 1; null when the total is unknown.</summary>
    public double? Fraction => Total is > 0 && Completed is not null ? (double)Completed / Total.Value : null;

    /// <summary>True when the download has finished.</summary>
    public bool IsComplete => string.Equals(Status, "success", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// State of a platform. <see cref="ExecutablePath"/> is null for remote or configured endpoints, and when the server was
/// installed outside this library and its program cannot be found. <see cref="IsExternal"/> is true when a server answers at
/// the endpoint that this library did not start: an existing installation, which is used as it is.
/// </summary>
/// <param name="ProviderId">The id of the provider.</param>
/// <param name="IsInstalled">Whether the platform's program is installed (or a server answers, for an external one).</param>
/// <param name="ExecutablePath">Path of the program, when found.</param>
/// <param name="IsRunning">Whether a server answers.</param>
/// <param name="Version">Server version, when the platform reports it.</param>
/// <param name="Endpoint">Address of the server's API.</param>
/// <param name="IsExternal">True when a server that this library did not start answers at the endpoint.</param>
public sealed record ProviderStatus(
    string ProviderId,
    bool IsInstalled,
    string? ExecutablePath,
    bool IsRunning,
    string? Version,
    Uri Endpoint,
    bool IsExternal = false);

/// <summary>Result of <c>InstallAsync</c>.</summary>
/// <param name="Succeeded">Whether the platform is installed and usable.</param>
/// <param name="Method">How it was installed, for example "winget", "apt" or "download"; null when nothing was installed.</param>
/// <param name="Message">Explains the outcome, or what the person must do next.</param>
/// <param name="ExecutablePath">Path of the installed program, when known.</param>
public sealed record InstallResult(bool Succeeded, string? Method, string Message, string? ExecutablePath);
