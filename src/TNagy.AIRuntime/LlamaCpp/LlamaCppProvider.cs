using System.Collections.Concurrent;
using System.ComponentModel;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using TNagy.AIRuntime.Internal;

namespace TNagy.AIRuntime.LlamaCpp;

/// <summary>
/// Local model provider for llama.cpp. It installs or locates <c>llama-server</c> and keeps GGUF files in
/// <see cref="LlamaCppOptions.ModelsDirectory"/>. Each loaded model runs in its own <c>llama-server</c> process on its
/// own port, so several models can be served at the same time. Chat and embedding clients route each request to the
/// server of their model.
/// </summary>
/// <remarks>
/// Models are GGUF files. Download them by passing an https URL to <see cref="PullModelAsync"/>. Every server uses the
/// host of <see cref="ManagedServerOptions.Endpoint"/>; the first model takes its port and the next models take the next free ports.
/// </remarks>
public sealed class LlamaCppProvider : ILocalModelProvider, IModelLifecycle, IDisposable, IGovernedProvider
{
    public const string ProviderId = "llamacpp";

    private const long ProgressStepBytes = 8L * 1024 * 1024;
    private const int PortSearchRange = 100;

    private readonly LlamaCppOptions _options;
    private readonly IReadOnlyList<IPackageManager> _packageManagers;
    private readonly HttpClient _http;
    private readonly bool _ownsHttpClient;
    private readonly Uri _endpoint;
    private readonly ILogger _logger;
    private readonly IdleMonitor? _idle;
    private readonly SemaphoreSlim _lock = new(1, 1);

    // Running servers by full model path. Remembered paths are restarted after StopAsync or an idle stop.
    private readonly Dictionary<string, RunningServer> _servers = new(StringComparer.Ordinal);
    private readonly HashSet<string> _remembered = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, IChatClient> _chatClients = new();
    private readonly ConcurrentDictionary<string, IEmbeddingGenerator<string, Embedding<float>>> _embeddingClients = new();
    private bool _disposed;
    private ResourceGovernor _governor = new(null);
    private string _owner = ProviderId;

    /// <param name="options">Provider options. Null uses defaults.</param>
    /// <param name="processRunner">Runs package manager commands. Null uses a system process runner.</param>
    /// <param name="httpClient">HTTP client. Its timeout should be infinite because downloads stream for a long time. Null creates one.</param>
    /// <param name="logger">Logger. Null uses <see cref="ManagedServerOptions.Logger"/>, then nothing is logged.</param>
    public LlamaCppProvider(LlamaCppOptions? options = null, IProcessRunner? processRunner = null, HttpClient? httpClient = null, ILogger? logger = null)
    {
        _options = options ?? new LlamaCppOptions();
        _packageManagers = _options.PackageManagers ?? DefaultPackageManagers.Create(processRunner);
        _ownsHttpClient = httpClient is null;
        _http = httpClient ?? new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        _endpoint = _options.Endpoint;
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

    void IGovernedProvider.AttachGovernor(ResourceGovernor governor, string ownerId)
    {
        _governor = governor;
        _owner = ownerId;
    }

    /// <summary>Nothing to sync: this provider knows its own servers, and the ledger tracks them directly.</summary>
    Task IGovernedProvider.SyncWithGovernorAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public string Id => ProviderId;

    public string DisplayName => "llama.cpp";

    public LlamaCppOptions Options => _options;

    /// <summary>Running means at least one model server answers, or a server that this library did not start answers at the endpoint.</summary>
    public async Task<ProviderStatus> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        var executable = LlamaCppLocator.Find(_options);
        var running = await AnyServerReadyAsync(cancellationToken);
        return new ProviderStatus(Id, executable is not null, executable, running, Version: null, _endpoint);
    }

    public async Task<InstallResult> InstallAsync(CancellationToken cancellationToken = default)
    {
        var existing = LlamaCppLocator.Find(_options);
        if (existing is not null)
        {
            return new InstallResult(true, null, "llama.cpp is already installed.", existing);
        }

        return await PackageInstallation.InstallAsync(
            DisplayName,
            () => LlamaCppLocator.Find(_options),
            _packageManagers,
            _options.PackageIds,
            "Install it with winget (Windows) or Homebrew (macOS and Linux), or build llama.cpp yourself from https://github.com/ggml-org/llama.cpp and set LlamaCppOptions.ExecutablePath.",
            _logger,
            cancellationToken);
    }

    /// <summary>
    /// Starts a server for every model that was loaded before and is not running now. Without remembered models there is
    /// nothing to start, so this returns without error.
    /// </summary>
    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            foreach (var path in _remembered.Where(p => !_servers.ContainsKey(p)).ToList())
            {
                await LaunchLocked(path, cancellationToken);
            }
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Lists the GGUF files in <see cref="LlamaCppOptions.ModelsDirectory"/>, including subfolders.</summary>
    public Task<IReadOnlyList<LocalModelInfo>> ListModelsAsync(CancellationToken cancellationToken = default)
    {
        var directory = ModelsDirectory();
        IReadOnlyList<LocalModelInfo> models = Directory.Exists(directory)
            ? Directory.EnumerateFiles(directory, "*.gguf", SearchOption.AllDirectories)
                .Select(file =>
                {
                    var info = new FileInfo(file);
                    return new LocalModelInfo(
                        Path.GetRelativePath(directory, file),
                        info.Length,
                        new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero),
                        Digest: null,
                        Family: null,
                        ParameterSize: null,
                        Quantization: null);
                })
                .OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
                .ToList()
            : [];
        return Task.FromResult(models);
    }

    /// <summary>
    /// Downloads a GGUF file from an https URL into the models directory. The model name is the URL. Free disk space is
    /// checked against the Content-Length before the download starts; the file is written as .part and renamed when complete.
    /// </summary>
    public async IAsyncEnumerable<PullProgress> PullModelAsync(
        string model,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        if (!Uri.TryCreate(model, UriKind.Absolute, out var url) || url.Scheme is not ("http" or "https"))
        {
            throw new LocalAIException(
                "llama.cpp models are GGUF files. Pass an https URL to a .gguf file to download it, for example " +
                "https://huggingface.co/<repo>/resolve/main/<file>.gguf. Local files are loaded by path.");
        }

        var fileName = Path.GetFileName(Uri.UnescapeDataString(url.AbsolutePath));
        if (fileName.Length == 0 || fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || !fileName.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase))
        {
            throw new LocalAIException($"The URL '{model}' does not end in a .gguf file name.");
        }

        var directory = ModelsDirectory();
        var target = Path.Combine(directory, fileName);
        if (File.Exists(target))
        {
            var existing = new FileInfo(target).Length;
            yield return new PullProgress("success", existing, existing);
            yield break;
        }

        using var activity = _idle?.Begin();
        Directory.CreateDirectory(directory);

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new LocalAIException($"Downloading '{model}' failed with HTTP {(int)response.StatusCode}.");
        }

        var total = response.Content.Headers.ContentLength;
        using var disk = _governor.Reserve(StorageProbe(directory), total ?? 0);

        _logger.LogInformation("Downloading {File} ({Bytes} bytes) to {Directory}", fileName, total?.ToString(CultureInfo.InvariantCulture) ?? "unknown", directory);

        var partial = target + ".part";
        var completed = false;
        long done = 0;
        try
        {
            await using (var input = await response.Content.ReadAsStreamAsync(cancellationToken))
            await using (var output = File.Create(partial))
            {
                var buffer = new byte[81920];
                long lastReported = 0;
                int read;
                while ((read = await input.ReadAsync(buffer, cancellationToken)) > 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                    done += read;
                    if (done - lastReported >= ProgressStepBytes || done == total)
                    {
                        lastReported = done;
                        if (total is { } expectedTotal)
                        {
                            disk.Update(StorageProbe(directory), Math.Max(0, expectedTotal - done));
                        }

                        yield return new PullProgress("downloading", total, done);
                    }
                }
            }

            File.Move(partial, target, overwrite: true);
            completed = true;
        }
        finally
        {
            if (!completed)
            {
                TryDelete(partial);
            }
        }

        _logger.LogInformation("Downloaded {File}", fileName);
        yield return new PullProgress("success", done, done);
    }

    /// <summary>Deletes a model file. A server running that model is stopped first. Only files inside the models directory are deleted.</summary>
    public async Task DeleteModelAsync(string model, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        var path = ResolveModelPath(model, mustExist: true);
        EnsureInsideModelsDirectory(path);

        await _lock.WaitAsync(cancellationToken);
        try
        {
            StopServerLocked(path, "model deleted");
            _remembered.Remove(path);
        }
        finally
        {
            _lock.Release();
        }

        File.Delete(path);
        _logger.LogInformation("Deleted model {Model}", model);
    }

    /// <summary>Lists the models with a running server, with their system memory use (the server process's resident memory).</summary>
    public async Task<IReadOnlyList<LoadedModelInfo>> ListLoadedModelsAsync(CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            return _servers
                .Select(pair => new LoadedModelInfo(
                    DisplayNameOf(pair.Key),
                    FileSize(pair.Key),
                    SizeVramBytes: null,
                    ExpiresAt: null,
                    SystemMemoryBytes: pair.Value.Process.WorkingSetBytes))
                .ToList();
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>
    /// Loads a model by starting a llama-server for it on a free port. Other loaded models keep running.
    /// <paramref name="keepAlive"/> is ignored: the model stays loaded until it is unloaded or the server stops.
    /// Logs a warning when the model file is larger than the available system memory.
    /// </summary>
    public async Task LoadModelAsync(string model, TimeSpan? keepAlive = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        var path = ResolveModelPath(model, mustExist: true);

        using var activity = _idle?.Begin();
        await _lock.WaitAsync(cancellationToken);
        try
        {
            if (!_servers.ContainsKey(path))
            {
                await LaunchLocked(path, cancellationToken);
            }

            _remembered.Add(path);
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Unloads a model by stopping its server. Other models are not affected.</summary>
    public async Task UnloadModelAsync(string model, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        var path = ResolveModelPath(model, mustExist: false);

        await _lock.WaitAsync(cancellationToken);
        try
        {
            StopServerLocked(path, "model unloaded");
            _remembered.Remove(path);
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Disk space of the models directory, and the bytes used by model files and unfinished downloads.</summary>
    public Task<StorageInfo> GetStorageInfoAsync(CancellationToken cancellationToken = default)
    {
        var directory = ModelsDirectory();
        var (models, partial) = DiskSpace.MeasureDirectory(directory);
        return Task.FromResult(StorageProbe(directory) with { ModelBytes = models, PartialDownloadBytes = partial });
    }

    /// <summary>System memory total and availability, to judge whether another model fits.</summary>
    public Task<SystemMemoryInfo> GetMemoryInfoAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(MemoryProbe());

    /// <summary>Stops every llama-server this provider started. Servers started elsewhere are left alone. Remembered models are kept.</summary>
    public async Task<bool> StopAsync(CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            if (_servers.Count == 0)
            {
                return false;
            }

            foreach (var path in _servers.Keys.ToList())
            {
                StopServerLocked(path, "stopped on request");
            }

            return true;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>
    /// Restarts the servers this provider started, and starts the remembered models that are not running. Throws when no server
    /// of this library runs and a server that this library did not start answers at the endpoint.
    /// </summary>
    public async Task RestartAsync(CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            if (_servers.Count == 0 && await TryGetHealthStatusAsync(_endpoint, cancellationToken) is not null)
            {
                throw new ProviderUnavailableException(
                    $"A server at {_endpoint} was not started by this library, so it cannot be restarted here. Restart it yourself.");
            }

            foreach (var path in _servers.Keys.ToList())
            {
                StopServerLocked(path, "restart");
            }

            foreach (var path in _remembered.ToList())
            {
                await LaunchLocked(path, cancellationToken);
            }
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>
    /// Returns a chat client for a model. Each request is routed to the server of that model; the server is started when it is
    /// not running and <see cref="LlamaCppOptions.AutoStartServer"/> is true.
    /// </summary>
    public IChatClient CreateChatClient(string model, ChatClientOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        return new ManagedChatClient(
            async ct =>
            {
                var endpoint = await EnsureForRequestAsync(model, ct);
                var maxRetries = ChatClientPipeline.ResolveMaxRetries(options, endpoint);
                var inner = _chatClients.GetOrAdd(
                    Key(endpoint, model, maxRetries),
                    _ => OpenAICompatibleClients.CreateChatClient(OpenAIBase(endpoint), apiKey: null, model, maxRetries: maxRetries));
                return ChatClientPipeline.Decorate(inner, options, fallbackByDefault: false);
            },
            _idle);
    }

    /// <summary>Returns an embedding generator routed like <see cref="CreateChatClient"/>. Servers need "--embeddings" in <see cref="LlamaCppOptions.ServerArguments"/>.</summary>
    public IEmbeddingGenerator<string, Embedding<float>> CreateEmbeddingGenerator(string model)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        return new ManagedEmbeddingGenerator(
            async ct =>
            {
                var endpoint = await EnsureForRequestAsync(model, ct);
                return _embeddingClients.GetOrAdd(Key(endpoint, model), _ => OpenAICompatibleClients.CreateEmbeddingGenerator(OpenAIBase(endpoint), apiKey: null, model));
            },
            _idle);
    }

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
            foreach (var path in _servers.Keys.ToList())
            {
                if (_options.StopServerOnDispose)
                {
                    _servers[path].Process.Stop();
                }

                _servers[path].Process.Dispose();
            }

            _servers.Clear();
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
    /// Returns the endpoint of the server for <paramref name="model"/>, starting it when needed. A server that this library did
    /// not start is used when nothing of this library runs and it answers at the endpoint.
    /// </summary>
    private async Task<Uri> EnsureForRequestAsync(string model, CancellationToken cancellationToken)
    {
        var path = ResolveModelPath(model, mustExist: true);
        await _lock.WaitAsync(cancellationToken);
        try
        {
            if (_servers.TryGetValue(path, out var running))
            {
                return running.Endpoint;
            }

            if (_servers.Count == 0 && await TryGetHealthStatusAsync(_endpoint, cancellationToken) is not null)
            {
                return _endpoint;
            }

            if (!_options.AutoStartServer)
            {
                throw new ProviderUnavailableException($"The model '{model}' is not loaded and automatic start is disabled.");
            }

            await LaunchLocked(path, cancellationToken);
            _remembered.Add(path);
            return _servers[path].Endpoint;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Starts llama-server for a model file on a free port and waits until it is ready. Requires <see cref="_lock"/>.</summary>
    private async Task LaunchLocked(string path, CancellationToken cancellationToken)
    {
        var executable = LlamaCppLocator.Find(_options)
            ?? throw new ProviderNotInstalledException("llama.cpp is not installed (llama-server was not found). Call InstallAsync first.");

        var size = FileSize(path);
        if (size == 0)
        {
            throw new LocalAIException($"Model file '{path}' was not found.");
        }

        if (MemoryProbe().AvailableBytes is { } available && size > available)
        {
            _logger.LogWarning(
                "Model {Model} is {Size} bytes but only {Available} bytes of system memory are available; it may not fit.",
                DisplayNameOf(path), size, available);
        }

        var port = AllocatePort();
        var endpoint = new UriBuilder(_endpoint) { Port = port }.Uri;
        var ticket = _governor.Admit(_owner, path, size);

        var arguments = new List<string>
        {
            "-m", path,
            "--host", _endpoint.Host,
            "--port", port.ToString(CultureInfo.InvariantCulture),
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

        _logger.LogInformation("Started llama-server for {Model} at {Endpoint}", DisplayNameOf(path), endpoint);
        _servers[path] = new RunningServer(process, endpoint);
        _idle?.Arm();

        var deadline = DateTimeOffset.UtcNow + _options.StartupTimeout;
        try
        {
            while (DateTimeOffset.UtcNow < deadline)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (await TryGetHealthStatusAsync(endpoint, cancellationToken) == 200)
                {
                    ticket.Complete(size, expiresAt: null);
                    _logger.LogInformation("Loaded model {Model}", DisplayNameOf(path));
                    return;
                }

                if (process.HasExited)
                {
                    _servers.Remove(path);
                    _governor.Release(_owner, path);
                    process.Dispose();
                    if (_servers.Count == 0)
                    {
                        _idle?.Disarm();
                    }

                    throw new ProviderUnavailableException(
                        $"'llama-server' exited with code {process.ExitCodeOrUnknown}. Output: {process.RecentOutput}");
                }

                await Task.Delay(250, cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
            // A server that is still loading must not stay registered: later requests would be routed to it before it is ready.
            StopServerLocked(path, "cancelled during startup");
            throw;
        }

        StopServerLocked(path, "did not become ready during startup");
        throw new ProviderUnavailableException($"'llama-server' did not load '{DisplayNameOf(path)}' within {_options.StartupTimeout} at {endpoint}.");
    }

    /// <summary>Stops the server of one model if it runs. Requires <see cref="_lock"/>.</summary>
    private void StopServerLocked(string path, string reason)
    {
        _governor.Release(_owner, path);
        if (!_servers.Remove(path, out var server))
        {
            return;
        }

        server.Process.Stop();
        server.Process.Dispose();
        _logger.LogInformation("Stopped llama-server for {Model} ({Reason})", DisplayNameOf(path), reason);
        if (_servers.Count == 0)
        {
            _idle?.Disarm();
        }
    }

    /// <summary>Idle callback: stops every server while nothing is in flight. Remembered models restart on the next request.</summary>
    private async Task StopIfIdleAsync()
    {
        await _lock.WaitAsync();
        try
        {
            if (_servers.Count == 0 || _idle is null || !_idle.IsIdle)
            {
                return;
            }

            foreach (var path in _servers.Keys.ToList())
            {
                StopServerLocked(path, $"idle for {_options.StopIfIdleAfter}");
            }
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>First free port from the endpoint's port upward, skipping ports used by running servers.</summary>
    private int AllocatePort()
    {
        var used = _servers.Values.Select(s => s.Endpoint.Port).ToHashSet();
        for (var port = _endpoint.Port; port < _endpoint.Port + PortSearchRange && port <= 65535; port++)
        {
            if (!used.Contains(port) && IsPortFree(port))
            {
                return port;
            }
        }

        throw new ProviderUnavailableException($"No free port found from {_endpoint.Port} to {_endpoint.Port + PortSearchRange - 1}.");
    }

    private static bool IsPortFree(int port)
    {
        try
        {
            var listener = new TcpListener(IPAddress.Loopback, port);
            listener.Start();
            listener.Stop();
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }

    private async Task<bool> AnyServerReadyAsync(CancellationToken cancellationToken)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            if (_servers.Count > 0)
            {
                return true;
            }
        }
        finally
        {
            _lock.Release();
        }

        return await TryGetHealthStatusAsync(_endpoint, cancellationToken) == 200;
    }

    /// <summary>Calls GET /health. Returns the HTTP status (200 ready, 503 loading), or null when nothing answers.</summary>
    private async Task<int?> TryGetHealthStatusAsync(Uri endpoint, CancellationToken cancellationToken)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(2));

            using var response = await _http.GetAsync(new Uri(endpoint, "health"), timeout.Token);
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

    private string ModelsDirectory() => Path.GetFullPath(_options.ModelsDirectory);

    /// <summary>Resolves a model name (a path relative to the models directory) or a full path to a file.</summary>
    private string ResolveModelPath(string model, bool mustExist)
    {
        var directory = ModelsDirectory();
        var path = Path.IsPathRooted(model)
            ? Path.GetFullPath(model)
            : Path.GetFullPath(Path.Combine(directory, model));

        if (mustExist && !File.Exists(path))
        {
            throw new LocalAIException(
                $"Model '{model}' was not found in '{directory}'. Download it with PullModelAsync, or pass the full path to a .gguf file.");
        }

        return path;
    }

    private void EnsureInsideModelsDirectory(string path)
    {
        var directory = ModelsDirectory();
        if (!path.StartsWith(directory + Path.DirectorySeparatorChar, PlatformInfo.IsWindows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
        {
            throw new LocalAIException($"'{path}' is outside the models directory '{directory}' and will not be deleted.");
        }
    }

    private string DisplayNameOf(string path)
    {
        var directory = ModelsDirectory();
        return path.StartsWith(directory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            ? Path.GetRelativePath(directory, path)
            : Path.GetFileName(path);
    }

    private static long FileSize(string path) => File.Exists(path) ? new FileInfo(path).Length : 0;

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
            // Best effort: the partial file is replaced by the next download attempt.
        }
    }

    private static string Key(Uri endpoint, string model) => endpoint + "|" + model;

    private static string Key(Uri endpoint, string model, int? maxRetries) => Key(endpoint, model) + "|" + maxRetries;

    /// <summary>Base address of a server's OpenAI-compatible API, for example http://127.0.0.1:8081/v1/.</summary>
    private static Uri OpenAIBase(Uri endpoint) => new(endpoint, "v1/");

    private sealed record RunningServer(ServerProcess Process, Uri Endpoint);
}
