namespace TNagy.AIRuntime.Ollama;

public sealed class OllamaOptions
{
    /// <summary>Address of the Ollama HTTP API.</summary>
    public Uri Endpoint { get; set; } = new("http://127.0.0.1:11434/");

    /// <summary>Optional explicit path to the ollama executable. When null it is searched on PATH and in known install locations.</summary>
    public string? ExecutablePath { get; set; }

    /// <summary>Start "ollama serve" when the server is not reachable. Only applies to local endpoints.</summary>
    public bool AutoStartServer { get; set; } = true;

    /// <summary>Stop a server process started by this provider when the provider is disposed.</summary>
    public bool StopServerOnDispose { get; set; }

    /// <summary>How long to wait for a started server to respond.</summary>
    public TimeSpan StartupTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Extra environment variables for the server process, for example OLLAMA_MODELS.</summary>
    public IDictionary<string, string> ServerEnvironment { get; set; } = new Dictionary<string, string>();

    /// <summary>Package managers to try for installation, in order. Null uses <see cref="DefaultPackageManagers"/>.</summary>
    public IReadOnlyList<IPackageManager>? PackageManagers { get; set; }

    /// <summary>Package id of Ollama per package manager name.</summary>
    public IDictionary<string, string> PackageIds { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        [WinGetPackageManager.ManagerName] = "Ollama.Ollama",
        [HomebrewPackageManager.ManagerName] = "ollama",
    };
}
