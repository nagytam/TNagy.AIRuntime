using Microsoft.Extensions.Logging;

namespace TNagy.AIRuntime;

/// <summary>Options shared by platforms whose server this library can install and start: Ollama and llama.cpp.</summary>
public abstract class ManagedServerOptions
{
    protected ManagedServerOptions(Uri defaultEndpoint)
    {
        ArgumentNullException.ThrowIfNull(defaultEndpoint);
        Endpoint = defaultEndpoint;
    }

    /// <summary>Address of the server's HTTP API.</summary>
    public Uri Endpoint { get; set; }

    /// <summary>Optional explicit path to the server executable. When null it is searched on PATH and in known install locations.</summary>
    public string? ExecutablePath { get; set; }

    /// <summary>Start the server when it is not reachable and a request needs it. Only applies to local endpoints.</summary>
    public bool AutoStartServer { get; set; } = true;

    /// <summary>Stop a server process started by this library when the provider is disposed.</summary>
    public bool StopServerOnDispose { get; set; }

    /// <summary>
    /// Stop a server process started by this library after it has been idle (no requests in flight) for this long.
    /// The next request starts it again when <see cref="AutoStartServer"/> is true. Null keeps the server running.
    /// Servers that were not started by this library are never stopped.
    /// </summary>
    public TimeSpan? StopIfIdleAfter { get; set; }

    /// <summary>How long to wait for a started server to respond.</summary>
    public TimeSpan StartupTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Extra environment variables for the server process.</summary>
    public IDictionary<string, string> ServerEnvironment { get; set; } = new Dictionary<string, string>();

    /// <summary>Package managers to try for installation, in order. Null uses <see cref="DefaultPackageManagers"/>.</summary>
    public IReadOnlyList<IPackageManager>? PackageManagers { get; set; }

    /// <summary>Package id per package manager name, for example "winget" or "apt".</summary>
    public IDictionary<string, string> PackageIds { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Logger for installation, server start and stop, idle stops and model operations. Null uses the logger factory of
    /// <see cref="LocalAIRuntimeBuilder.WithLoggerFactory"/> when set, otherwise nothing is logged.
    /// </summary>
    public ILogger? Logger { get; set; }
}
