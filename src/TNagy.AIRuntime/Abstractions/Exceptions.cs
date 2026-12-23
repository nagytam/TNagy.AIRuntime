namespace TNagy.AIRuntime;

/// <summary>Base class for errors raised by this library.</summary>
public class LocalAIException : Exception
{
    /// <param name="message">What went wrong, written for the person who reads it.</param>
    public LocalAIException(string message) : base(message) { }

    /// <param name="message">What went wrong, written for the person who reads it.</param>
    /// <param name="innerException">The error that caused this one.</param>
    public LocalAIException(string message, Exception innerException) : base(message, innerException) { }
}

/// <summary>The runtime executable could not be found and is not installed.</summary>
public sealed class ProviderNotInstalledException : LocalAIException
{
    /// <param name="message">What is missing and how to install it.</param>
    public ProviderNotInstalledException(string message) : base(message) { }
}

/// <summary>A model download or install needs more free disk space than is available.</summary>
public sealed class InsufficientDiskSpaceException : LocalAIException
{
    /// <param name="path">The directory whose volume is too full.</param>
    /// <param name="requiredBytes">Bytes the operation needs, including the safety margin.</param>
    /// <param name="freeBytes">Bytes free on the volume.</param>
    public InsufficientDiskSpaceException(string path, long requiredBytes, long freeBytes)
        : base($"Not enough free disk space at '{path}': {requiredBytes:N0} bytes needed, {freeBytes:N0} bytes available.")
    {
        Path = path;
        RequiredBytes = requiredBytes;
        FreeBytes = freeBytes;
    }

    /// <summary>The directory whose volume is too full.</summary>
    public string Path { get; }

    /// <summary>Bytes the operation needs, including the safety margin.</summary>
    public long RequiredBytes { get; }

    /// <summary>Bytes free on the volume when the check ran.</summary>
    public long FreeBytes { get; }
}

/// <summary>
/// A model load would exceed <see cref="ResourceLimits.MaxModelMemoryBytes"/>, counting the models that all providers of the
/// runtime hold or are loading.
/// </summary>
public sealed class InsufficientModelMemoryException : LocalAIException
{
    /// <param name="model">The model that does not fit.</param>
    /// <param name="requiredBytes">Estimated memory the model needs.</param>
    /// <param name="availableBytes">Memory still free under the limit.</param>
    /// <param name="limitBytes">The limit shared by all providers.</param>
    public InsufficientModelMemoryException(string model, long requiredBytes, long availableBytes, long limitBytes)
        : base($"Not enough model memory for '{model}': {requiredBytes:N0} bytes needed, {availableBytes:N0} bytes free of the {limitBytes:N0}-byte limit shared by all providers.")
    {
        Model = model;
        RequiredBytes = requiredBytes;
        AvailableBytes = availableBytes;
        LimitBytes = limitBytes;
    }

    /// <summary>The model that does not fit.</summary>
    public string Model { get; }

    /// <summary>Estimated memory the model needs.</summary>
    public long RequiredBytes { get; }

    /// <summary>Memory still free under the limit.</summary>
    public long AvailableBytes { get; }

    /// <summary>The limit shared by all providers.</summary>
    public long LimitBytes { get; }
}

/// <summary>The runtime is installed but its server is not reachable and could not be started.</summary>
public sealed class ProviderUnavailableException : LocalAIException
{
    /// <param name="message">Why the server is not available.</param>
    public ProviderUnavailableException(string message) : base(message) { }

    /// <param name="message">Why the server is not available.</param>
    /// <param name="innerException">The error that caused this one.</param>
    public ProviderUnavailableException(string message, Exception innerException) : base(message, innerException) { }
}
