namespace TNagy.AIRuntime;

/// <summary>A model offered by a platform.</summary>
public sealed record LocalModelInfo(
    string Name,
    long SizeBytes,
    DateTimeOffset? ModifiedAt,
    string? Digest,
    string? Family,
    string? ParameterSize,
    string? Quantization);

/// <summary>Progress of a model download. <see cref="Fraction"/> is null when the size is unknown.</summary>
public sealed record PullProgress(string Status, long? Total, long? Completed)
{
    public double? Fraction => Total is > 0 && Completed is not null ? (double)Completed / Total.Value : null;

    public bool IsComplete => string.Equals(Status, "success", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// State of a platform. <see cref="ExecutablePath"/> is null for remote or configured endpoints, and when the server was
/// installed outside this library and its program cannot be found. <see cref="IsExternal"/> is true when a server answers at
/// the endpoint that this library did not start: an existing installation, which is used as it is.
/// </summary>
public sealed record ProviderStatus(
    string ProviderId,
    bool IsInstalled,
    string? ExecutablePath,
    bool IsRunning,
    string? Version,
    Uri Endpoint,
    bool IsExternal = false);

public sealed record InstallResult(bool Succeeded, string? Method, string Message, string? ExecutablePath);
