using System.Collections.Concurrent;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using TNagy.AIRuntime.Internal;

namespace TNagy.AIRuntime.MlxLm;

/// <summary>Options for the mlx-lm provider (Apple's MLX models on Apple silicon).</summary>
public sealed class MlxLmOptions : ManagedServerOptions
{
    private const string VenvFolderName = "mlx-lm";

    public MlxLmOptions() : base(new Uri("http://127.0.0.1:8090/"))
    {
        // Loading a model from the Hugging Face cache can take a while.
        StartupTimeout = TimeSpan.FromMinutes(3);
        VirtualEnvironmentDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TNagy.AIRuntime", VenvFolderName);
        HuggingFaceHubDirectory = DefaultHubDirectory();
    }

    /// <summary>
    /// Folder of the Python virtual environment that holds mlx-lm. <see cref="MlxLmProvider.InstallAsync"/> creates it, so the
    /// install does not touch the system Python (Homebrew Python refuses global pip installs).
    /// </summary>
    public string VirtualEnvironmentDirectory { get; set; }

    /// <summary>Python used to create the virtual environment. Null searches python3 on PATH.</summary>
    public string? PythonPath { get; set; }

    /// <summary>
    /// Hugging Face hub cache. Models are repositories such as <c>mlx-community/Llama-3.2-3B-Instruct-4bit</c>, stored here.
    /// The default honors HF_HUB_CACHE and HF_HOME.
    /// </summary>
    public string HuggingFaceHubDirectory { get; set; }

    /// <summary>Extra arguments for <c>mlx_lm.server</c>, for example "--max-tokens" "4096".</summary>
    public IList<string> ServerArguments { get; set; } = new List<string>();

    public static string DefaultHubDirectory()
    {
        var hub = Environment.GetEnvironmentVariable("HF_HUB_CACHE");
        if (!string.IsNullOrWhiteSpace(hub))
        {
            return hub;
        }

        var home = Environment.GetEnvironmentVariable("HF_HOME");
        if (!string.IsNullOrWhiteSpace(home))
        {
            return Path.Combine(home, "hub");
        }

        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache", "huggingface", "hub");
    }
}

/// <summary>
/// Local model provider for mlx-lm (<c>mlx_lm.server</c>), which runs MLX models on Apple silicon Macs. This library installs
/// mlx-lm into its own virtual environment with pip. Models are Hugging Face repositories, downloaded into the Hugging Face hub
/// cache. The server loads one model at a time: loading another model restarts it.
/// </summary>
/// <remarks>
/// mlx-lm does not serve embeddings through this provider, so <see cref="CreateEmbeddingGenerator"/> throws.
/// </remarks>
public sealed class MlxLmProvider : ILocalModelProvider, IModelLifecycle, IDisposable, IGovernedProvider
{
    public const string ProviderId = "mlx-lm";

    /// <summary>Retries of a chat request that fails in transport, unless the caller sets <see cref="ChatClientOptions.MaxRetries"/>.</summary>
    internal const int MlxChatRetries = 2;

    private static readonly Regex RepositoryPattern = new(@"^[A-Za-z0-9._-]+/[A-Za-z0-9._-]+$", RegexOptions.CultureInvariant);
    private const string DownloadScript = "import sys\nfrom huggingface_hub import snapshot_download\nsnapshot_download(sys.argv[1])";
    private const string VersionScript = "import importlib.metadata as m\nprint(m.version('mlx-lm'))";

    private readonly MlxLmOptions _options;
    private readonly IProcessRunner _runner;
    private readonly HttpClient _http;
    private readonly bool _ownsHttpClient;
    private readonly Uri _endpoint;
    private readonly ILogger _logger;
    private readonly IdleMonitor? _idle;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly ConcurrentDictionary<string, IChatClient> _chatClients = new();

    // The one server this library runs, the model it serves, and the model to start again after StopAsync or an idle stop.
    private ServerProcess? _server;
    private string? _loadedModel;
    private string? _remembered;
    private bool _disposed;

    /// <param name="options">Provider options. Null uses defaults.</param>
    /// <param name="processRunner">Runs pip and Python. Null uses a system process runner.</param>
    /// <param name="httpClient">HTTP client. Its timeout should be infinite because model downloads take long. Null creates one.</param>
    /// <param name="logger">Logger. Null uses <see cref="ManagedServerOptions.Logger"/>, then nothing is logged.</param>
    public MlxLmProvider(MlxLmOptions? options = null, IProcessRunner? processRunner = null, HttpClient? httpClient = null, ILogger? logger = null)
    {
        _options = options ?? new MlxLmOptions();
        _runner = processRunner ?? new SystemProcessRunner();
        _ownsHttpClient = httpClient is null;
        _http = httpClient ?? new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        _endpoint = Normalize(_options.Endpoint);
        _logger = logger ?? _options.Logger ?? NullLogger.Instance;
        if (_options.StopIfIdleAfter is { } idleAfter)
        {
            _idle = new IdleMonitor(idleAfter, StopIfIdleAsync, _logger);
        }
    }

    /// <summary>Reports free space of a directory. Replaced in tests.</summary>
    internal Func<string, StorageInfo> StorageProbe { get; set; } = DiskSpace.Query;

    /// <summary>Reports system memory. Replaced in tests.</summary>
    internal Func<SystemMemoryInfo> MemoryProbe { get; set; } = SystemMemory.Query;

    private ResourceGovernor _governor = new(null);
    private string _owner = ProviderId;
    private string? _version;

    void IGovernedProvider.AttachGovernor(ResourceGovernor governor, string ownerId)
    {
        _governor = governor;
        _owner = ownerId;
    }

    /// <summary>Nothing to sync: the provider tracks the one server it runs.</summary>
    Task IGovernedProvider.SyncWithGovernorAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public string Id => ProviderId;

    public string DisplayName => "mlx-lm";

    public MlxLmOptions Options => _options;

    /// <summary>Whether mlx-lm can run here: macOS on Apple silicon.</summary>
    public static bool IsSupportedOnThisMachine => PlatformInfo.IsMacOS && PlatformInfo.Architecture == "Arm64";

    /// <summary>Installed means the server program is found. Running means a model server answers at the endpoint.</summary>
    public async Task<ProviderStatus> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        var executable = ServerExecutable();
        var running = await ServerReadyAsync(cancellationToken);
        var version = executable is null ? null : await InstalledVersionAsync(cancellationToken);
        return new ProviderStatus(Id, executable is not null, executable, running, version, _endpoint);
    }

    /// <summary>Creates the virtual environment and installs mlx-lm with pip. Does nothing when mlx_lm.server is already present.</summary>
    public async Task<InstallResult> InstallAsync(CancellationToken cancellationToken = default)
    {
        if (!IsSupportedOnThisMachine)
        {
            return new InstallResult(false, null,
                $"mlx-lm runs only on macOS with Apple silicon. This machine is {PlatformInfo.OperatingSystemName} ({PlatformInfo.Architecture}).", null);
        }

        if (ServerExecutable() is { } existing)
        {
            return new InstallResult(true, null, "mlx-lm is already installed.", existing);
        }

        var python = _options.PythonPath ?? ExecutableLocator.FindOnPath("python3");
        if (python is null)
        {
            return new InstallResult(false, null, "Python 3 was not found. Install it (for example with 'brew install python') or set MlxLmOptions.PythonPath.", null);
        }

        var venv = Path.GetFullPath(_options.VirtualEnvironmentDirectory);
        _logger.LogInformation("Creating mlx-lm virtual environment at {Directory}", venv);
        var created = await _runner.RunAsync(python, ["-m", "venv", venv], cancellationToken);
        if (!created.Succeeded)
        {
            return new InstallResult(false, "pip", $"Creating the virtual environment failed: {Shorten(created.StandardError, created.StandardOutput)}", null);
        }

        var pip = await _runner.RunAsync(VenvPython(venv), ["-m", "pip", "install", "--upgrade", "mlx-lm"], cancellationToken);
        if (!pip.Succeeded)
        {
            return new InstallResult(false, "pip", $"'pip install mlx-lm' failed: {Shorten(pip.StandardError, pip.StandardOutput)}", null);
        }

        var installed = ServerExecutable();
        return installed is null
            ? new InstallResult(false, "pip", "pip reported success but mlx_lm.server was not found.", null)
            : new InstallResult(true, "pip", "Installed mlx-lm with pip.", installed);
    }

    /// <summary>Starts the server again for the model that was loaded before, when there is one. Otherwise there is nothing to start.</summary>
    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        var model = _remembered;
        if (model is not null)
        {
            await EnsureServerAsync(model, cancellationToken);
        }
    }

    /// <summary>Lists the models in the Hugging Face hub cache that have finished downloading.</summary>
    public Task<IReadOnlyList<LocalModelInfo>> ListModelsAsync(CancellationToken cancellationToken = default)
    {
        var hub = Path.GetFullPath(_options.HuggingFaceHubDirectory);
        IReadOnlyList<LocalModelInfo> models = Directory.Exists(hub)
            ? Directory.EnumerateDirectories(hub, "models--*")
                .Where(dir => Directory.Exists(Path.Combine(dir, "snapshots")) && Directory.EnumerateFileSystemEntries(Path.Combine(dir, "snapshots")).Any())
                .Select(dir => new LocalModelInfo(
                    RepositoryOf(dir),
                    DirectorySize(dir),
                    new DateTimeOffset(new DirectoryInfo(dir).LastWriteTimeUtc, TimeSpan.Zero),
                    Digest: null, Family: null, ParameterSize: null, Quantization: null))
                .OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
                .ToList()
            : [];
        return Task.FromResult(models);
    }

    /// <summary>
    /// Downloads a model repository (for example <c>mlx-community/Llama-3.2-3B-Instruct-4bit</c>) into the hub cache with
    /// huggingface_hub, which mlx-lm installs. Progress is only "downloading" and "success".
    /// </summary>
    public async IAsyncEnumerable<PullProgress> PullModelAsync(
        string model,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        if (!RepositoryPattern.IsMatch(model))
        {
            throw new LocalAIException($"mlx-lm models are Hugging Face repositories such as 'mlx-community/Llama-3.2-3B-Instruct-4bit'. '{model}' is not one.");
        }

        var python = VenvPythonIfInstalled()
            ?? throw new ProviderNotInstalledException("mlx-lm is not installed. Call InstallAsync first.");

        yield return new PullProgress("downloading", null, null);
        var result = await _runner.RunAsync(python, ["-c", DownloadScript, model], cancellationToken);
        if (!result.Succeeded)
        {
            throw new LocalAIException($"Downloading '{model}' failed: {Shorten(result.StandardError, result.StandardOutput)}");
        }

        _logger.LogInformation("Downloaded model {Model}", model);
        yield return new PullProgress("success", null, null);
    }

    /// <summary>Deletes a model's folder from the hub cache. A server running that model is stopped first.</summary>
    public async Task DeleteModelAsync(string model, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        var hub = Path.GetFullPath(_options.HuggingFaceHubDirectory);
        var folder = Path.Combine(hub, "models--" + model.Replace("/", "--", StringComparison.Ordinal));
        if (!folder.StartsWith(hub + Path.DirectorySeparatorChar, PlatformInfo.IsWindows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)
            || !Directory.Exists(folder))
        {
            throw new LocalAIException($"Model '{model}' was not found in '{hub}'.");
        }

        await _lock.WaitAsync(cancellationToken);
        try
        {
            if (_loadedModel == model)
            {
                StopLocked("model deleted");
            }

            if (_remembered == model)
            {
                _remembered = null;
            }
        }
        finally
        {
            _lock.Release();
        }

        Directory.Delete(folder, recursive: true);
        _logger.LogInformation("Deleted model {Model}", model);
    }

    public async Task<IReadOnlyList<LoadedModelInfo>> ListLoadedModelsAsync(CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            var loaded = new List<LoadedModelInfo>();
            if (_server is not null && _loadedModel is not null)
            {
                loaded.Add(new LoadedModelInfo(_loadedModel, 0, SizeVramBytes: null, ExpiresAt: null, SystemMemoryBytes: _server.WorkingSetBytes));
            }

            return loaded;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Starts the server with the model and keeps it as the model to restart. <paramref name="keepAlive"/> is ignored.</summary>
    public async Task LoadModelAsync(string model, TimeSpan? keepAlive = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        using var activity = _idle?.Begin();
        await EnsureServerAsync(model, cancellationToken);
    }

    /// <summary>Stops the server when it runs this model. The model is not restarted later.</summary>
    public async Task UnloadModelAsync(string model, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        await _lock.WaitAsync(cancellationToken);
        try
        {
            if (_loadedModel == model)
            {
                StopLocked("model unloaded");
            }

            if (_remembered == model)
            {
                _remembered = null;
            }
        }
        finally
        {
            _lock.Release();
        }
    }

    public Task<StorageInfo> GetStorageInfoAsync(CancellationToken cancellationToken = default)
    {
        var hub = Path.GetFullPath(_options.HuggingFaceHubDirectory);
        return Task.FromResult(StorageProbe(hub) with { ModelBytes = DirectorySize(hub) });
    }

    public Task<SystemMemoryInfo> GetMemoryInfoAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(MemoryProbe());

    public async Task<bool> StopAsync(CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            if (_server is null)
            {
                return false;
            }

            StopLocked("stopped on request");
            return true;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Restarts the server with the remembered model. Throws when a server that this library did not start answers at the endpoint.</summary>
    public async Task RestartAsync(CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            if (_server is null && await TryGetStatusAsync(cancellationToken) is not null)
            {
                throw new ProviderUnavailableException(
                    $"A server at {_endpoint} was not started by this library, so it cannot be restarted here. Restart it yourself.");
            }

            StopLocked("restart");
            if (_remembered is { } model)
            {
                await LaunchLocked(model, cancellationToken);
            }
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>
    /// Returns a chat client for a model. Each request makes sure the server runs this model, starting or switching it when needed.
    /// </summary>
    public IChatClient CreateChatClient(string model, ChatClientOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        return new ManagedChatClient(
            async ct =>
            {
                var endpoint = await EnsureServerAsync(model, ct);
                // mlx_lm.server sometimes closes a new connection without answering when a request follows the previous one
                // at once. The server never handles such a request, so sending it again is safe. Loopback endpoints get no
                // retries by default, so MLX sets its own.
                var maxRetries = options?.MaxRetries ?? MlxChatRetries;
                var inner = _chatClients.GetOrAdd(
                    $"{endpoint}|{model}|{maxRetries}",
                    _ => OpenAICompatibleClients.CreateChatClient(new Uri(endpoint, "v1/"), apiKey: null, model, maxRetries: maxRetries));
                return new SpecialTokenChatClient(ChatClientPipeline.Decorate(inner, options, fallbackByDefault: false));
            },
            _idle);
    }

    /// <summary>mlx-lm does not serve embeddings through this provider.</summary>
    public IEmbeddingGenerator<string, Embedding<float>> CreateEmbeddingGenerator(string model) =>
        throw new LocalAIException("mlx-lm does not serve embeddings through this library. Use another provider for embeddings.");

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _lock.Wait();
        try
        {
            if (_server is not null)
            {
                if (_options.StopServerOnDispose)
                {
                    _server.Stop();
                }

                _server.Dispose();
                _server = null;
            }

            _governor.ReleaseOwner(_owner);
        }
        finally
        {
            _lock.Release();
        }

        _idle?.Dispose();
        _lock.Dispose();
        if (_ownsHttpClient)
        {
            _http.Dispose();
        }
    }

    /// <summary>
    /// Returns the endpoint of a server that runs <paramref name="model"/>. Starts the server, or switches it to the model, when
    /// needed. A server that this library did not start is used as it is when nothing of this library runs.
    /// </summary>
    private async Task<Uri> EnsureServerAsync(string model, CancellationToken cancellationToken)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            if (_server is { HasExited: false } && _loadedModel == model)
            {
                return _endpoint;
            }

            if (_server is null && await TryGetStatusAsync(cancellationToken) is not null)
            {
                return _endpoint;
            }

            if (!_options.AutoStartServer)
            {
                throw new ProviderUnavailableException($"The model '{model}' is not loaded and automatic start is disabled.");
            }

            StopLocked("switching to another model");
            await LaunchLocked(model, cancellationToken);
            _remembered = model;
            return _endpoint;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Starts mlx_lm.server for a model and waits until it answers. Requires <see cref="_lock"/>.</summary>
    private async Task LaunchLocked(string model, CancellationToken cancellationToken)
    {
        if (!IsSupportedOnThisMachine)
        {
            throw new ProviderUnavailableException("mlx-lm runs only on macOS with Apple silicon.");
        }

        var executable = ServerExecutable()
            ?? throw new ProviderNotInstalledException("mlx-lm is not installed (mlx_lm.server was not found). Call InstallAsync first.");

        var size = DirectorySize(Path.Combine(
            Path.GetFullPath(_options.HuggingFaceHubDirectory), "models--" + model.Replace("/", "--", StringComparison.Ordinal)));
        var ticket = _governor.Admit(_owner, model, size);

        var arguments = new List<string>
        {
            "--model", model,
            "--host", _endpoint.Host,
            "--port", _endpoint.Port.ToString(CultureInfo.InvariantCulture),
        };
        arguments.AddRange(_options.ServerArguments);

        ServerProcess process;
        try
        {
            process = ServerProcess.Start(executable, arguments, _options.ServerEnvironment);
        }
        catch (Win32Exception ex)
        {
            ticket.Abandon();
            throw new ProviderUnavailableException($"Could not start '{executable}': {ex.Message}", ex);
        }
        catch
        {
            ticket.Abandon();
            throw;
        }

        _logger.LogInformation("Started mlx_lm.server for {Model} at {Endpoint}", model, _endpoint);
        _server = process;
        _loadedModel = model;
        _idle?.Arm();

        var deadline = DateTimeOffset.UtcNow + _options.StartupTimeout;
        try
        {
            while (DateTimeOffset.UtcNow < deadline)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (await TryGetStatusAsync(cancellationToken) == 200)
                {
                    ticket.Complete(size, expiresAt: null);
                    _logger.LogInformation("Loaded model {Model}", model);
                    return;
                }

                if (process.HasExited)
                {
                    var output = process.RecentOutput;
                    _governor.Release(_owner, model);
                    _server = null;
                    _loadedModel = null;
                    process.Dispose();
                    _idle?.Disarm();
                    throw new ProviderUnavailableException($"'mlx_lm.server' exited with code {process.ExitCodeOrUnknown}. Output: {output}");
                }

                await Task.Delay(250, cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
            // A server that is still loading must not stay registered: later requests would be routed to it before it is ready.
            StopLocked("cancelled during startup");
            throw;
        }

        StopLocked("did not become ready during startup");
        throw new ProviderUnavailableException($"'mlx_lm.server' did not load '{model}' within {_options.StartupTimeout} at {_endpoint}.");
    }

    /// <summary>Stops the server of this library if it runs. Requires <see cref="_lock"/>.</summary>
    private void StopLocked(string reason)
    {
        if (_server is null)
        {
            return;
        }

        var model = _loadedModel;
        _server.Stop();
        _server.Dispose();
        _server = null;
        _loadedModel = null;
        if (model is not null)
        {
            _governor.Release(_owner, model);
        }

        _logger.LogInformation("Stopped mlx_lm.server for {Model} ({Reason})", model, reason);
        _idle?.Disarm();
    }

    /// <summary>Idle callback: stops the server while nothing is in flight. The remembered model starts again on the next request.</summary>
    private async Task StopIfIdleAsync()
    {
        await _lock.WaitAsync();
        try
        {
            if (_server is not null && _idle is { IsIdle: true })
            {
                StopLocked($"idle for {_options.StopIfIdleAfter}");
            }
        }
        finally
        {
            _lock.Release();
        }
    }

    private string? ServerExecutable()
    {
        if (!string.IsNullOrWhiteSpace(_options.ExecutablePath))
        {
            return File.Exists(_options.ExecutablePath) ? Path.GetFullPath(_options.ExecutablePath) : null;
        }

        var inVenv = Path.Combine(Path.GetFullPath(_options.VirtualEnvironmentDirectory), "bin", "mlx_lm.server");
        return File.Exists(inVenv) ? inVenv : ExecutableLocator.FindOnPath("mlx_lm.server");
    }

    /// <summary>Version of the installed mlx-lm package, read once from the virtual environment's package metadata. Null when unknown.</summary>
    private async Task<string?> InstalledVersionAsync(CancellationToken cancellationToken)
    {
        if (_version is not null)
        {
            return _version;
        }

        var python = VenvPythonIfInstalled();
        if (python is null)
        {
            return null;
        }

        var result = await _runner.RunAsync(python, ["-c", VersionScript], cancellationToken);
        var version = result.Succeeded ? result.StandardOutput.Trim() : string.Empty;
        _version = version.Length > 0 ? version : null;
        return _version;
    }

    private string? VenvPythonIfInstalled()
    {
        var python = VenvPython(Path.GetFullPath(_options.VirtualEnvironmentDirectory));
        return File.Exists(python) ? python : null;
    }

    private static string VenvPython(string venv) => Path.Combine(venv, "bin", "python3");

    /// <summary>GET /v1/models. Returns the HTTP status, or null when nothing answers.</summary>
    private async Task<int?> TryGetStatusAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(2));
            using var response = await _http.GetAsync(new Uri(_endpoint, "v1/models"), timeout.Token);
            return (int)response.StatusCode;
        }
        catch (HttpRequestException)
        {
            return null;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    private async Task<bool> ServerReadyAsync(CancellationToken cancellationToken)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            if (_server is { HasExited: false })
            {
                return true;
            }
        }
        finally
        {
            _lock.Release();
        }

        return await TryGetStatusAsync(cancellationToken) == 200;
    }

    /// <summary>Repository name of a hub folder, for example models--mlx-community--X becomes mlx-community/X.</summary>
    internal static string RepositoryOf(string hubFolder)
    {
        var name = Path.GetFileName(hubFolder);
        return name.StartsWith("models--", StringComparison.Ordinal)
            ? name["models--".Length..].Replace("--", "/", StringComparison.Ordinal)
            : name;
    }

    private static long DirectorySize(string path)
    {
        if (!Directory.Exists(path))
        {
            return 0;
        }

        long total = 0;
        foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
        {
            try
            {
                total += new FileInfo(file).Length;
            }
            catch (IOException)
            {
                // A file that vanished during the scan is skipped.
            }
        }

        return total;
    }

    private static Uri Normalize(Uri endpoint)
    {
        var text = endpoint.ToString();
        return new Uri(text.EndsWith('/') ? text : text + "/");
    }

    private static string Shorten(string primary, string fallback)
    {
        var text = (string.IsNullOrWhiteSpace(primary) ? fallback : primary).Trim();
        return text.Length > 300 ? text[..300] + "..." : text;
    }
}
