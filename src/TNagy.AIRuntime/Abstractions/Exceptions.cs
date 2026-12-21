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

/// <summary>The runtime is installed but its server is not reachable and could not be started.</summary>
public sealed class ProviderUnavailableException : LocalAIException
{
    public ProviderUnavailableException(string message) : base(message) { }

    public ProviderUnavailableException(string message, Exception innerException) : base(message, innerException) { }
}
