
namespace TNagy.AIRuntime.LlamaCpp;

/// <summary>Options for the llama.cpp provider (llama-server).</summary>
public sealed class LlamaCppOptions : ManagedServerOptions
{
    public LlamaCppOptions() : base(new Uri("http://127.0.0.1:8080/"))
    {
        // Loading a large GGUF file can take much longer than starting Ollama.
        StartupTimeout = TimeSpan.FromMinutes(2);
        ModelsDirectory = DefaultModelsDirectory();
        PackageIds[WinGetPackageManager.ManagerName] = "ggml.llamacpp";
        PackageIds[HomebrewPackageManager.ManagerName] = "llama.cpp";
    }

    /// <summary>
    /// Directory that holds GGUF model files. Models are listed from here, downloads go here, and disk space is checked here.
    /// The default is the llama.cpp cache directory.
    /// </summary>
    public string ModelsDirectory { get; set; }

    /// <summary>Extra arguments for llama-server, for example "-ngl" "99" or "-c" "8192". Add "--embeddings" to serve embeddings.</summary>
    public IList<string> ServerArguments { get; set; } = new List<string>();

    /// <summary>The llama.cpp cache directory: %LOCALAPPDATA%\llama.cpp on Windows, otherwise ~/.cache/llama.cpp.</summary>
    public static string DefaultModelsDirectory()
    {
        if (PlatformInfo.IsWindows)
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "llama.cpp");
        }

        var cache = Environment.GetEnvironmentVariable("XDG_CACHE_HOME");
        var root = string.IsNullOrWhiteSpace(cache)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache")
            : cache;
        return Path.Combine(root, "llama.cpp");
    }
}
