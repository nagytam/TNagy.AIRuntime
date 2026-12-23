using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using TNagy.AIRuntime.Internal;
using TNagy.AIRuntime.OpenAICompatible;

namespace TNagy.AIRuntime.Ollama;

/// <summary>
/// Local model provider for Ollama. Works on Linux, Windows and macOS: it locates or installs the
/// executable (winget, apt or Homebrew), starts "ollama serve" when needed, manages models and loaded models over the native API,
/// and serves chat and embeddings through Ollama's OpenAI-compatible /v1 endpoint via Microsoft.Extensions.AI.
/// </summary>
/// <remarks>
/// An Ollama server that this library did not start (an existing installation, or one started by hand or as a service) is used as it
/// is: it is not installed or started by this library, model lists come from the OpenAI-compatible /v1/models endpoint, and chat and
/// embeddings go through /v1. Operations that the OpenAI-compatible API does not offer (download, delete, load, unload, loaded models)
/// still use Ollama's native API, which every Ollama server has.
/// </remarks>
public sealed class OllamaProvider : ILocalModelProvider, IModelLifecycle, IDisposable, IGovernedProvider
{
    public const string ProviderId = "ollama";

    private readonly OllamaOptions _options;
    private readonly IReadOnlyList<IPackageManager> _packageManagers;
    private readonly HttpClient _http;
    private readonly bool _ownsHttpClient;
    private readonly OllamaApiClient _api;
    private readonly OpenAICompatibleProvider _openAi;
    private readonly ILogger _logger;
    private readonly IdleMonitor? _idle;
    private readonly SemaphoreSlim _startLock = new(1, 1);
    private ServerProcess? _serverProcess;
    private bool _disposed;
    private ResourceGovernor _governor = new(null);
    private string _owner = ProviderId;

    /// <param name="options">Provider options. Null uses defaults.</param>
    /// <param name="processRunner">Runs package manager commands. Null uses a system process runner.</param>
    /// <param name="httpClient">HTTP client. Its timeout should be infinite because model pulls stream for a long time. Null creates one.</param>
    /// <param name="logger">Logger. Null uses <see cref="ManagedServerOptions.Logger"/>, then nothing is logged.</param>
    public OllamaProvider(OllamaOptions? options = null, IProcessRunner? processRunner = null, HttpClient? httpClient = null, ILogger? logger = null)
    {
        _options = options ?? new OllamaOptions();
        _packageManagers = _options.PackageManagers ?? DefaultPackageManagers.Create(processRunner);
        _ownsHttpClient = httpClient is null;
        _http = httpClient ?? new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        _api = new OllamaApiClient(_http, _options.Endpoint);
        _openAi = new OpenAICompatibleProvider(new OpenAICompatibleOptions(ProviderId, "Ollama", OpenAIBase()), _http);
        _logger = logger ?? _options.Logger ?? NullLogger.Instance;
        if (_options.StopIfIdleAfter is { } idleAfter)
        {
            _idle = new IdleMonitor(idleAfter, StopIfIdleAsync, _logger);
        }
    }

    void IGovernedProvider.AttachGovernor(ResourceGovernor governor, string ownerId)
    {
        _governor = governor;
        _owner = ownerId;
    }

    /// <summary>
    /// Replaces the ledger's entries for Ollama with what Ollama reports as loaded. Ollama unloads models by itself when their
    /// keep-alive expires, so the ledger cannot know that without asking.
    /// </summary>
    Task IGovernedProvider.SyncWithGovernorAsync(CancellationToken cancellationToken) => SyncLedgerAsync(cancellationToken);

    /// <summary>
    /// The ledger is bookkeeping for the memory limit: when Ollama cannot report its models, the load goes on with the ledger as it is.
    /// </summary>
    private async Task SyncLedgerBestEffortAsync(CancellationToken cancellationToken)
    {
        try
        {
            await SyncLedgerAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is LocalAIException or HttpRequestException)
        {
            _logger.LogDebug(ex, "Could not read the loaded models of Ollama; the memory ledger was not refreshed.");
        }
    }

    /// <summary>Size of a pulled model from /api/tags, or 0 when it cannot be read. The size only has to be an estimate.</summary>
    private async Task<long> ModelSizeBestEffortAsync(string key, CancellationToken cancellationToken)
    {
        try
        {
            return (await _api.GetModelsAsync(cancellationToken)).FirstOrDefault(m => NormalizeName(m.Name) == key)?.Size ?? 0;
        }
        catch (Exception ex) when (ex is LocalAIException or HttpRequestException)
        {
            _logger.LogDebug(ex, "Could not read the size of {Model} from Ollama.", key);
            return 0;
        }
    }

    private async Task SyncLedgerAsync(CancellationToken cancellationToken)
    {
        var loaded = await ListLoadedModelsAsync(cancellationToken);
        _governor.Reconcile(_owner, loaded.Select(m => (NormalizeName(m.Name), m.SizeBytes, m.ExpiresAt)));
    }

    /// <summary>Ollama names a model "name:tag", and "name" alone means "name:latest".</summary>
    private static string NormalizeName(string model) => model.Contains(':', StringComparison.Ordinal) ? model : model + ":latest";

    /// <summary>Reports free space of the model directory. Replaced in tests.</summary>
    internal Func<string, StorageInfo> StorageProbe { get; set; } = DiskSpace.Query;

    public string Id => ProviderId;

    public string DisplayName => "Ollama";

    public OllamaOptions Options => _options;

    public async Task<ProviderStatus> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        var executable = OllamaLocator.Find(_options);
        var version = await _api.TryGetVersionAsync(cancellationToken);
        var external = version is not null && !IsOwnedServerRunning;

        // A server that answers is installed, even when its program is not where the locator looks.
        return new ProviderStatus(Id, executable is not null || external, executable, version is not null, version, _options.Endpoint, external);
    }

    public async Task<InstallResult> InstallAsync(CancellationToken cancellationToken = default)
    {
        var existing = OllamaLocator.Find(_options);
        if (existing is not null)
        {
            return new InstallResult(true, null, "Ollama is already installed.", existing);
        }

        if (await _api.TryGetVersionAsync(cancellationToken) is not null)
        {
            return new InstallResult(true, null,
                $"An Ollama server already answers at {_options.Endpoint}. It is used as it is; this library did not install it.", null);
        }

        if (_options.Download is { } download)
        {
            return await DownloadInstallAsync(download, cancellationToken);
        }

        return await PackageInstallation.InstallAsync(
            DisplayName,
            () => OllamaLocator.Find(_options),
            _packageManagers,
            _options.PackageIds,
            "Install it with winget (Windows), apt (Debian and Ubuntu) or Homebrew (macOS and Linux), or install Ollama manually from https://ollama.com/download.",
            _logger,
            cancellationToken);
    }

    private async Task<InstallResult> DownloadInstallAsync(OllamaDownloadOptions download, CancellationToken cancellationToken)
    {
        try
        {
            var downloader = new OllamaDownloader(_http, download, _logger);
            var binary = await downloader.InstallAsync(
                PlatformInfo.IsWindows, PlatformInfo.IsMacOS, RuntimeInformation.ProcessArchitecture, cancellationToken);
            return new InstallResult(true, "download", $"Downloaded Ollama {download.Version} from GitHub.", binary);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or InvalidOperationException or JsonException)
        {
            _logger.LogWarning(ex, "Could not download Ollama {Version}", download.Version);
            return new InstallResult(false, "download", $"Could not download Ollama {download.Version}: {ex.Message}", null);
        }
    }

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        if (await _api.TryGetVersionAsync(cancellationToken) is not null)
        {
            return;
        }

        if (!IsLocalEndpoint(_options.Endpoint))
        {
            throw new ProviderUnavailableException($"Ollama at {_options.Endpoint} is not reachable. Automatic start only works for local endpoints.");
        }

        await _startLock.WaitAsync(cancellationToken);
        try
        {
            if (await _api.TryGetVersionAsync(cancellationToken) is not null)
            {
                return;
            }

            await LaunchLocked(cancellationToken);
        }
        finally
        {
            _startLock.Release();
        }
    }

    /// <inheritdoc/>
    public Task<IReadOnlyList<string>> ListAvailableModelsAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(OllamaLibrary.Names);

    public async Task<IReadOnlyList<LocalModelInfo>> ListModelsAsync(CancellationToken cancellationToken = default)
    {
        await EnsureServerAsync(cancellationToken);
        if (!IsOwnedServerRunning)
        {
            // An existing server: its model list comes from the OpenAI-compatible endpoint.
            return await _openAi.ListModelsAsync(cancellationToken);
        }

        var entries = await _api.GetModelsAsync(cancellationToken);
        return entries
            .Select(e => new LocalModelInfo(
                e.Name,
                e.Size,
                e.ModifiedAt,
                e.Digest,
                e.Details?.Family,
                e.Details?.ParameterSize,
                e.Details?.QuantizationLevel))
            .ToList();
    }

    /// <summary>
    /// Downloads a model. Before the layers download, the free space of the model directory is checked against the size of
    /// each layer; when it does not fit, the pull stops with <see cref="InsufficientDiskSpaceException"/>.
    /// </summary>
    public async IAsyncEnumerable<PullProgress> PullModelAsync(
        string model,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        using var activity = _idle?.Begin();
        await EnsureServerAsync(cancellationToken);

        var modelsDirectory = ResolveModelsDirectory();
        var request = new OllamaPullRequest { Model = model, Stream = true };
        DiskReservation? disk = null;
        try
        {
            await foreach (var line in _api.PostStreamAsync(
                               "api/pull", request,
                               OllamaJsonContext.Default.OllamaPullRequest,
                               OllamaJsonContext.Default.OllamaPullLine,
                               cancellationToken))
            {
                if (!string.IsNullOrEmpty(line.Error))
                {
                    throw new LocalAIException($"Pulling '{model}' failed: {line.Error}");
                }

                if (line.Total is { } total and > 0)
                {
                    // Ollama reports one layer at a time: the bytes still to write are those of the current layer.
                    var remaining = Math.Max(0, total - (line.Completed ?? 0));
                    if (disk is null)
                    {
                        disk = _governor.Reserve(StorageProbe(modelsDirectory), remaining);
                    }
                    else
                    {
                        disk.Update(StorageProbe(modelsDirectory), remaining);
                    }
                }

                yield return new PullProgress(line.Status ?? string.Empty, line.Total, line.Completed);
            }
        }
        finally
        {
            disk?.Dispose();
        }
    }

    public async Task DeleteModelAsync(string model, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        await EnsureServerAsync(cancellationToken);
        await _api.DeleteAsync("api/delete", new OllamaModelRequest { Model = model }, OllamaJsonContext.Default.OllamaModelRequest, cancellationToken);
    }

    /// <summary>Lists the models Ollama holds in memory (GET api/ps). Does not start the server.</summary>
    public async Task<IReadOnlyList<LoadedModelInfo>> ListLoadedModelsAsync(CancellationToken cancellationToken = default)
    {
        if (await _api.TryGetVersionAsync(cancellationToken) is null)
        {
            return [];
        }

        var running = await _api.GetRunningModelsAsync(cancellationToken);
        return running
            .Select(m => new LoadedModelInfo(m.Name, m.Size, m.SizeVram, m.ExpiresAt, SystemMemoryBytes: Math.Max(0, m.Size - m.SizeVram)))
            .ToList();
    }

    /// <summary>
    /// Loads a model into memory with an empty generate request. Starts the server when needed. The model is admitted to the
    /// runtime's memory limit first, so a load that would exceed it fails before Ollama is asked to load it.
    /// </summary>
    public async Task LoadModelAsync(string model, TimeSpan? keepAlive = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        using var activity = _idle?.Begin();
        await EnsureServerAsync(cancellationToken);
        var key = NormalizeName(model);
        await SyncLedgerBestEffortAsync(cancellationToken);
        var size = await ModelSizeBestEffortAsync(key, cancellationToken);
        var ticket = _governor.Admit(_owner, key, size);

        var request = new OllamaGenerateRequest
        {
            Model = model,
            KeepAlive = keepAlive is { } span ? KeepAliveSeconds(span) : null,
        };
        try
        {
            await SendGenerateAsync(request, $"Loading '{model}'", cancellationToken);
        }
        catch
        {
            ticket.Abandon();
            throw;
        }

        // The next sync replaces this estimate with the size and expiry that Ollama reports.
        ticket.Complete(size, expiresAt: null);
        _logger.LogInformation("Loaded model {Model}", model);
    }

    /// <summary>
    /// keep_alive in whole seconds. A positive span is rounded up, so that a span under one second does not become "0",
    /// which would unload the model at once.
    /// </summary>
    private static string KeepAliveSeconds(TimeSpan span) =>
        span > TimeSpan.Zero
            ? Math.Max(1L, (long)Math.Ceiling(span.TotalSeconds)).ToString(CultureInfo.InvariantCulture)
            : "0";

    /// <summary>Unloads a model from memory (keep_alive 0). Does nothing when the server is not running.</summary>
    public async Task UnloadModelAsync(string model, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        if (await _api.TryGetVersionAsync(cancellationToken) is null)
        {
            return;
        }

        var request = new OllamaGenerateRequest { Model = model, KeepAlive = "0" };
        await SendGenerateAsync(request, $"Unloading '{model}'", cancellationToken);
        _governor.Release(_owner, NormalizeName(model));
        _logger.LogInformation("Unloaded model {Model}", model);
    }

    /// <summary>Free and total space of the directory that holds Ollama models.</summary>
    public Task<StorageInfo> GetStorageInfoAsync(CancellationToken cancellationToken = default)
    {
        var directory = ResolveModelsDirectory();
        var (models, partial) = DiskSpace.MeasureDirectory(directory);
        return Task.FromResult(StorageProbe(directory) with { ModelBytes = models, PartialDownloadBytes = partial });
    }

    /// <summary>System memory total and availability. Ollama loads models into system memory and GPU memory; see <see cref="ListLoadedModelsAsync"/>.</summary>
    public Task<SystemMemoryInfo> GetMemoryInfoAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(SystemMemory.Query());

    /// <summary>Stops the "ollama serve" process this provider started. A server started elsewhere is left alone.</summary>
    public async Task<bool> StopAsync(CancellationToken cancellationToken = default)
    {
        await _startLock.WaitAsync(cancellationToken);
        try
        {
            if (_serverProcess is not { HasExited: false })
            {
                return false;
            }

            StopOwnedServer("stopped on request");
            return true;
        }
        finally
        {
            _startLock.Release();
        }
    }

    /// <summary>
    /// Restarts the server this provider started, or starts it when it is not running. Throws when Ollama is running
    /// but was started outside this library.
    /// </summary>
    public async Task RestartAsync(CancellationToken cancellationToken = default)
    {
        await _startLock.WaitAsync(cancellationToken);
        try
        {
            var owned = _serverProcess is { HasExited: false };
            if (!owned && await _api.TryGetVersionAsync(cancellationToken) is not null)
            {
                throw new ProviderUnavailableException(
                    $"Ollama at {_options.Endpoint} was not started by this library, so it cannot be restarted here. Restart it yourself.");
            }

            if (owned)
            {
                StopOwnedServer("restart");
            }
        }
        finally
        {
            _startLock.Release();
        }

        await StartAsync(cancellationToken);
    }

    /// <summary>
    /// Returns an <see cref="IChatClient"/> for the model. Before each request the client starts the server when
    /// <see cref="ManagedServerOptions.AutoStartServer"/> is set, and it counts requests for <see cref="ManagedServerOptions.StopIfIdleAfter"/>.
    /// </summary>
    public IChatClient CreateChatClient(string model, ChatClientOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        var maxRetries = ChatClientPipeline.ResolveMaxRetries(options, _options.Endpoint);
        var inner = ChatClientPipeline.Decorate(
            OpenAICompatibleClients.CreateChatClient(OpenAIBase(), apiKey: null, model, _http, maxRetries),
            options,
            fallbackByDefault: true);
        return new ManagedChatClient(async ct => { await EnsureServerAsync(ct); return inner; }, _idle);
    }

    /// <inheritdoc />
    public IEmbeddingGenerator<string, Embedding<float>> CreateEmbeddingGenerator(string model)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        var inner = OpenAICompatibleClients.CreateEmbeddingGenerator(
            OpenAIBase(), apiKey: null, model, _http, ChatClientPipeline.ResolveMaxRetries(null, _options.Endpoint));
        return new ManagedEmbeddingGenerator(async ct => { await EnsureServerAsync(ct); return inner; }, _idle);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_options.StopServerOnDispose)
        {
            _serverProcess?.Stop();
        }

        _idle?.Dispose();
        _serverProcess?.Dispose();
        _governor.ReleaseOwner(_owner);
        _startLock.Dispose();
        if (_ownsHttpClient)
        {
            _http.Dispose();
        }
    }

    /// <summary>True when the "ollama serve" process this provider started is still running.</summary>
    private bool IsOwnedServerRunning => _serverProcess is { HasExited: false };

    /// <summary>Starts "ollama serve" and waits until it answers. Requires <see cref="_startLock"/> to be held.</summary>
    private async Task LaunchLocked(CancellationToken cancellationToken)
    {
        if (_serverProcess is null || _serverProcess.HasExited)
        {
            var executable = OllamaLocator.Find(_options)
                ?? throw new ProviderNotInstalledException("Ollama is not installed. Call InstallAsync first.");

            var environment = new Dictionary<string, string>(_options.ServerEnvironment)
            {
                ["OLLAMA_HOST"] = $"{_options.Endpoint.Host}:{_options.Endpoint.Port}",
            };
            if (_options.ModelsDirectory is { } modelsDirectory)
            {
                environment["OLLAMA_MODELS"] = modelsDirectory;
            }

            try
            {
                _serverProcess?.Dispose();
                _serverProcess = ServerProcess.Start(executable, ["serve"], environment);
            }
            catch (Win32Exception ex)
            {
                throw new ProviderUnavailableException($"Could not start '{executable}': {ex.Message}", ex);
            }

            _logger.LogInformation("Started ollama serve at {Endpoint} using {Executable}", _options.Endpoint, executable);
            _idle?.Arm();
        }

        var server = _serverProcess;
        var deadline = DateTimeOffset.UtcNow + _options.StartupTimeout;
        while (DateTimeOffset.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (await _api.TryGetVersionAsync(cancellationToken) is not null)
            {
                return;
            }

            if (server.HasExited)
            {
                throw new ProviderUnavailableException(
                    $"'ollama serve' exited with code {server.ExitCodeOrUnknown}. Output: {server.RecentOutput}");
            }

            await Task.Delay(250, cancellationToken);
        }

        StopOwnedServer("did not respond during startup");
        throw new ProviderUnavailableException($"'ollama serve' did not respond at {_options.Endpoint} within {_options.StartupTimeout}.");
    }

    /// <summary>Stops the process this provider started. Requires <see cref="_startLock"/> to be held.</summary>
    private void StopOwnedServer(string reason)
    {
        _idle?.Disarm();
        _serverProcess?.Stop();
        _governor.ReleaseOwner(_owner);
        _logger.LogInformation("Stopped ollama serve ({Reason})", reason);
    }

    /// <summary>Idle callback: stops the server only when it is still idle once the lock is held.</summary>
    private async Task StopIfIdleAsync()
    {
        await _startLock.WaitAsync();
        try
        {
            if (_serverProcess is not { HasExited: false } || _idle is null || !_idle.IsIdle)
            {
                return;
            }

            StopOwnedServer($"idle for {_options.StopIfIdleAfter}");
        }
        finally
        {
            _startLock.Release();
        }
    }

    private async Task SendGenerateAsync(OllamaGenerateRequest request, string action, CancellationToken cancellationToken)
    {
        await foreach (var response in _api.PostStreamAsync(
                           "api/generate", request,
                           OllamaJsonContext.Default.OllamaGenerateRequest,
                           OllamaJsonContext.Default.OllamaGenerateResponse,
                           cancellationToken))
        {
            if (!string.IsNullOrEmpty(response.Error))
            {
                throw new LocalAIException($"{action} failed: {response.Error}");
            }
        }
    }

    /// <summary>Directory for model files, from options, the server environment, OLLAMA_MODELS, or the default location.</summary>
    private string ResolveModelsDirectory()
    {
        if (!string.IsNullOrWhiteSpace(_options.ModelsDirectory))
        {
            return _options.ModelsDirectory;
        }

        if (_options.ServerEnvironment.TryGetValue("OLLAMA_MODELS", out var configured) && !string.IsNullOrWhiteSpace(configured))
        {
            return configured;
        }

        var fromEnvironment = Environment.GetEnvironmentVariable("OLLAMA_MODELS");
        return !string.IsNullOrWhiteSpace(fromEnvironment)
            ? fromEnvironment
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ollama", "models");
    }

    /// <summary>Base address of Ollama's OpenAI-compatible API, for example http://127.0.0.1:11434/v1/.</summary>
    private Uri OpenAIBase() => new(_options.Endpoint, "v1/");

    private async Task EnsureServerAsync(CancellationToken cancellationToken)
    {
        if (_options.AutoStartServer)
        {
            await StartAsync(cancellationToken);
            return;
        }

        if (await _api.TryGetVersionAsync(cancellationToken) is null)
        {
            throw new ProviderUnavailableException($"Ollama is not reachable at {_options.Endpoint}.");
        }
    }

    private static bool IsLocalEndpoint(Uri endpoint) =>
        endpoint.IsLoopback || string.Equals(endpoint.Host, "localhost", StringComparison.OrdinalIgnoreCase);
}
