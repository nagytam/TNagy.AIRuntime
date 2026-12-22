namespace TNagy.AIRuntime;

/// <summary>Base class for errors raised by this library.</summary>
public class LocalAIException : Exception
{
    public LocalAIException(string message) : base(message) { }

    public LocalAIException(string message, Exception innerException) : base(message, innerException) { }
}

/// <summary>The runtime executable could not be found and is not installed.</summary>
public sealed class ProviderNotInstalledException : LocalAIException
{
    public ProviderNotInstalledException(string message) : base(message) { }
}

/// <summary>A model download or install needs more free disk space than is available.</summary>
public sealed class InsufficientDiskSpaceException : LocalAIException
{
    public InsufficientDiskSpaceException(string path, long requiredBytes, long freeBytes)
        : base($"Not enough free disk space at '{path}': {requiredBytes:N0} bytes needed, {freeBytes:N0} bytes available.")
    {
        Path = path;
        RequiredBytes = requiredBytes;
        FreeBytes = freeBytes;
    }

    public string Path { get; }

    public long RequiredBytes { get; }

    public long FreeBytes { get; }
}

/// <summary>
/// A model load would exceed <see cref="ResourceLimits.MaxModelMemoryBytes"/>, counting the models that all providers of the
/// runtime hold or are loading.
/// </summary>
public sealed class InsufficientModelMemoryException : LocalAIException
{
    public InsufficientModelMemoryException(string model, long requiredBytes, long availableBytes, long limitBytes)
        : base($"Not enough model memory for '{model}': {requiredBytes:N0} bytes needed, {availableBytes:N0} bytes free of the {limitBytes:N0}-byte limit shared by all providers.")
    {
        Model = model;
        RequiredBytes = requiredBytes;
        AvailableBytes = availableBytes;
        LimitBytes = limitBytes;
    }

    public string Model { get; }

    public long RequiredBytes { get; }

    public long AvailableBytes { get; }

    public long LimitBytes { get; }
}

/// <summary>The runtime is installed but its server is not reachable and could not be started.</summary>
public sealed class ProviderUnavailableException : LocalAIException
{
    public ProviderUnavailableException(string message) : base(message) { }

    public ProviderUnavailableException(string message, Exception innerException) : base(message, innerException) { }
}
