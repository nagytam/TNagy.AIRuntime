
namespace TNagy.AIRuntime.Ollama;

public sealed class OllamaOptions : ManagedServerOptions
{
    public OllamaOptions() : base(new Uri("http://127.0.0.1:11434/"))
    {
        PackageIds[WinGetPackageManager.ManagerName] = "Ollama.Ollama";
        PackageIds[AptPackageManager.ManagerName] = "ollama";
        PackageIds[HomebrewPackageManager.ManagerName] = "ollama";
    }

    /// <summary>
    /// Directory for model files. It is passed to the server as OLLAMA_MODELS and used for disk space checks.
    /// Null uses OLLAMA_MODELS from <see cref="ManagedServerOptions.ServerEnvironment"/> or the environment, then ~/.ollama/models.
    /// </summary>
    public string? ModelsDirectory { get; set; }

    /// <summary>
    /// Installs a pinned Ollama release by downloading it from its GitHub release, into <see cref="OllamaDownloadOptions.Directory"/>,
    /// instead of using a package manager. Null (the default) installs with winget, apt or Homebrew. An Ollama that is already installed
    /// or answering is always used as it is, and never replaced.
    /// </summary>
    public OllamaDownloadOptions? Download { get; set; }
}
