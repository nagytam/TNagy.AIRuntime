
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
}
