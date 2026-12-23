using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using TNagy.AIRuntime.Internal;
using TNagy.AIRuntime.LlamaCpp;

namespace TNagy.AIRuntime.Llamafile;

/// <summary>Options for the llamafile provider.</summary>
public sealed class LlamafileOptions : ManagedServerOptions
{
    public LlamafileOptions() : base(new Uri("http://127.0.0.1:8180/"))
    {
        StartupTimeout = TimeSpan.FromMinutes(2);
        Version = "0.10.1";
        BinaryDirectory = Path.Combine(CacheRoot(), "bin");
        ModelsDirectory = Path.Combine(CacheRoot(), "models");
    }

    /// <summary>
    /// Release of mozilla-ai/llamafile that <see cref="LlamafileProvider.InstallAsync"/> downloads, for example "0.10.1".
    /// The release is pinned; change it here when a newer one is needed.
    /// </summary>
    public string Version { get; set; }

    /// <summary>
    /// Address of the llamafile binary for the release. Null builds it from <see cref="Version"/> for the current operating system.
    /// Set it when the release's asset names differ from the default.
    /// </summary>
    public Uri? DownloadUrl { get; set; }

    /// <summary>Folder that holds the downloaded llamafile program.</summary>
    public string BinaryDirectory { get; set; }

    /// <summary>
    /// Directory that holds GGUF model files, as for llama.cpp. Models are downloaded here from an https URL to a .gguf file, and
    /// listed from here.
    /// </summary>
    public string ModelsDirectory { get; set; }

    /// <summary>Extra arguments for llamafile's server, for example "-ngl" "99" or "-c" "8192". "--server" is always added.</summary>
    public IList<string> ServerArguments { get; set; } = new List<string>();

    private static string CacheRoot()
    {
        if (PlatformInfo.IsWindows)
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "llamafile");
        }

        var cache = Environment.GetEnvironmentVariable("XDG_CACHE_HOME");
        var root = string.IsNullOrWhiteSpace(cache)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache")
            : cache;
        return Path.Combine(root, "llamafile");
    }
}

/// <summary>
/// Local model provider for llamafile: a single executable that runs a llama.cpp server with GGUF models, on Windows, Linux and
/// macOS. The program is downloaded from the pinned mozilla-ai/llamafile release. Serving, model files and the lifecycle are the
/// same as for llama.cpp, so this provider delegates to <see cref="LlamaCppProvider"/> with llamafile as the executable.
/// </summary>
/// <remarks>
/// The download is not checked against a digest, because the release page does not publish one for every asset. It is made over
/// https from the URL built from <see cref="LlamafileOptions.Version"/>.
/// </remarks>
public sealed class LlamafileProvider : ILocalModelProvider, IModelLifecycle, IDisposable, IGovernedProvider
{
    public const string ProviderId = "llamafile";

    private readonly LlamafileOptions _options;
    private readonly LlamaCppProvider _inner;
    private readonly HttpClient _http;
    private readonly bool _ownsHttpClient;
    private readonly ILogger _logger;

    /// <param name="options">Provider options. Null uses defaults.</param>
    /// <param name="processRunner">Runs commands of the llama.cpp provider. Null uses a system process runner.</param>
    /// <param name="httpClient">HTTP client for downloads and the server. Null creates one.</param>
    /// <param name="logger">Logger. Null uses <see cref="ManagedServerOptions.Logger"/>, then nothing is logged.</param>
    public LlamafileProvider(LlamafileOptions? options = null, IProcessRunner? processRunner = null, HttpClient? httpClient = null, ILogger? logger = null)
    {
        _options = options ?? new LlamafileOptions();
        _ownsHttpClient = httpClient is null;
        _http = httpClient ?? new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        _logger = logger ?? _options.Logger ?? NullLogger.Instance;
        _inner = new LlamaCppProvider(ToLlamaCppOptions(), processRunner, _http, _logger);
    }

    public string Id => ProviderId;

    public string DisplayName => "llamafile";

    public LlamafileOptions Options => _options;

    /// <summary>Installed means the llamafile program is found. Running means a server answers at the endpoint.</summary>
    public async Task<ProviderStatus> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        var executable = FindExecutable();
        var status = await _inner.GetStatusAsync(cancellationToken);
        return status with { IsInstalled = executable is not null, ExecutablePath = executable };
    }

    /// <summary>Downloads the pinned llamafile release into <see cref="LlamafileOptions.BinaryDirectory"/>. Does nothing when it is present.</summary>
    public async Task<InstallResult> InstallAsync(CancellationToken cancellationToken = default)
    {
        if (FindExecutable() is { } existing)
        {
            _inner.Options.ExecutablePath = existing;
            return new InstallResult(true, "download", "llamafile is already installed.", existing);
        }

        var url = _options.DownloadUrl ?? DefaultDownloadUrl(_options.Version);
        if (url.Scheme != Uri.UriSchemeHttps)
        {
            return new InstallResult(false, "download", $"The llamafile download must use https: {url}", null);
        }

        var target = Path.Combine(Path.GetFullPath(_options.BinaryDirectory), BinaryName());
        try
        {
            await DownloadAsync(url, target, cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            _logger.LogWarning(ex, "Downloading llamafile from {Url} failed", url);
            return new InstallResult(false, "download", $"Downloading llamafile from {url} failed: {ex.Message}", null);
        }

        _inner.Options.ExecutablePath = target;
        _logger.LogInformation("Installed llamafile at {Path}", target);
        return new InstallResult(true, "download", $"Downloaded llamafile {_options.Version}.", target);
    }

    public Task StartAsync(CancellationToken cancellationToken = default)
    {
        UseExecutable();
        return _inner.StartAsync(cancellationToken);
    }

    public Task<IReadOnlyList<LocalModelInfo>> ListModelsAsync(CancellationToken cancellationToken = default) =>
        _inner.ListModelsAsync(cancellationToken);

    /// <summary>Downloads a GGUF file, as for llama.cpp: pass an https URL to the file.</summary>
    public IAsyncEnumerable<PullProgress> PullModelAsync(string model, CancellationToken cancellationToken = default) =>
        _inner.PullModelAsync(model, cancellationToken);

    public Task DeleteModelAsync(string model, CancellationToken cancellationToken = default) =>
        _inner.DeleteModelAsync(model, cancellationToken);

    public Task<IReadOnlyList<LoadedModelInfo>> ListLoadedModelsAsync(CancellationToken cancellationToken = default) =>
        _inner.ListLoadedModelsAsync(cancellationToken);

    public Task LoadModelAsync(string model, TimeSpan? keepAlive = null, CancellationToken cancellationToken = default)
    {
        UseExecutable();
        return _inner.LoadModelAsync(model, keepAlive, cancellationToken);
    }

    public Task UnloadModelAsync(string model, CancellationToken cancellationToken = default) =>
        _inner.UnloadModelAsync(model, cancellationToken);

    public Task<StorageInfo> GetStorageInfoAsync(CancellationToken cancellationToken = default) =>
        _inner.GetStorageInfoAsync(cancellationToken);

    public Task<SystemMemoryInfo> GetMemoryInfoAsync(CancellationToken cancellationToken = default) =>
        _inner.GetMemoryInfoAsync(cancellationToken);

    public Task<bool> StopAsync(CancellationToken cancellationToken = default) =>
        _inner.StopAsync(cancellationToken);

    public Task RestartAsync(CancellationToken cancellationToken = default)
    {
        UseExecutable();
        return _inner.RestartAsync(cancellationToken);
    }

    /// <summary>Returns a chat client for a GGUF model. The llamafile server for the model is started when needed.</summary>
    public IChatClient CreateChatClient(string model, ChatClientOptions? options = null)
    {
        UseExecutable();
        return _inner.CreateChatClient(model, options);
    }

    /// <summary>Returns an embedding generator for a GGUF model. Requires "--embeddings" in <see cref="LlamafileOptions.ServerArguments"/>.</summary>
    public IEmbeddingGenerator<string, Embedding<float>> CreateEmbeddingGenerator(string model)
    {
        UseExecutable();
        return _inner.CreateEmbeddingGenerator(model);
    }

    /// <summary>The inner llama.cpp provider runs the servers, so it charges them, under this provider's id.</summary>
    void IGovernedProvider.AttachGovernor(ResourceGovernor governor, string ownerId) => ((IGovernedProvider)_inner).AttachGovernor(governor, ownerId);

    Task IGovernedProvider.SyncWithGovernorAsync(CancellationToken cancellationToken) => ((IGovernedProvider)_inner).SyncWithGovernorAsync(cancellationToken);

    public void Dispose()
    {
        _inner.Dispose();
        if (_ownsHttpClient)
        {
            _http.Dispose();
        }
    }

    /// <summary>
    /// Points the llama.cpp provider at the llamafile program before it starts a server. Without it the provider would fall back to
    /// llama-server on PATH, which is a different program. Throws when llamafile is not installed.
    /// </summary>
    private void UseExecutable()
    {
        var executable = FindExecutable()
            ?? throw new ProviderNotInstalledException("llamafile is not installed. Call InstallAsync first.");
        _inner.Options.ExecutablePath = executable;
    }

    private string? FindExecutable()
    {
        if (!string.IsNullOrWhiteSpace(_options.ExecutablePath))
        {
            return File.Exists(_options.ExecutablePath) ? Path.GetFullPath(_options.ExecutablePath) : null;
        }

        var downloaded = Path.Combine(Path.GetFullPath(_options.BinaryDirectory), BinaryName());
        return File.Exists(downloaded) ? downloaded : ExecutableLocator.FindOnPath("llamafile");
    }

    private LlamaCppOptions ToLlamaCppOptions()
    {
        var arguments = new List<string> { "--server" };
        arguments.AddRange(_options.ServerArguments);

        return new LlamaCppOptions
        {
            Endpoint = _options.Endpoint,
            ExecutablePath = FindExecutable(),
            AutoStartServer = _options.AutoStartServer,
            StopServerOnDispose = _options.StopServerOnDispose,
            StopIfIdleAfter = _options.StopIfIdleAfter,
            StartupTimeout = _options.StartupTimeout,
            ServerEnvironment = _options.ServerEnvironment,
            Logger = _options.Logger,
            ModelsDirectory = _options.ModelsDirectory,
            ServerArguments = arguments,
        };
    }

    private static string BinaryName() => PlatformInfo.IsWindows ? "llamafile.exe" : "llamafile";

    /// <summary>
    /// The release asset for the current system, for example https://github.com/mozilla-ai/llamafile/releases/download/0.10.1/llamafile-0.10.1.
    /// Windows adds ".exe". Unverified against the release's asset list: set <see cref="LlamafileOptions.DownloadUrl"/> if it differs.
    /// </summary>
    internal static Uri DefaultDownloadUrl(string version)
    {
        var suffix = PlatformInfo.IsWindows ? ".exe" : string.Empty;
        return new Uri($"https://github.com/mozilla-ai/llamafile/releases/download/{version}/llamafile-{version}{suffix}");
    }

    private async Task DownloadAsync(Uri url, string target, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var partial = target + ".part";

        _logger.LogInformation("Downloading llamafile from {Url}", url);
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();

        var completed = false;
        try
        {
            await using (var input = await response.Content.ReadAsStreamAsync(cancellationToken))
            await using (var output = File.Create(partial))
            {
                await input.CopyToAsync(output, cancellationToken);
            }

            File.Move(partial, target, overwrite: true);
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(target,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                    UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                    UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            }

            completed = true;
        }
        finally
        {
            if (!completed && File.Exists(partial))
            {
                File.Delete(partial);
            }
        }
    }
}
