using System.ComponentModel;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;
using TNagy.AIRuntime.Internal;

namespace TNagy.AIRuntime.Ollama;

/// <summary>
/// Local model provider for Ollama. Works on Linux, Windows and macOS: it locates or installs the
/// executable, starts "ollama serve" when needed, manages models over the native API, and serves chat and
/// embeddings through Ollama's OpenAI-compatible /v1 endpoint via Microsoft.Extensions.AI.
/// </summary>
public sealed class OllamaProvider : ILocalModelProvider, IDisposable
{
    public const string ProviderId = "ollama";

    private readonly OllamaOptions _options;
    private readonly IReadOnlyList<IPackageManager> _packageManagers;
    private readonly HttpClient _http;
    private readonly bool _ownsHttpClient;
    private readonly OllamaApiClient _api;
    private readonly SemaphoreSlim _startLock = new(1, 1);
    private OllamaServerProcess? _serverProcess;
    private bool _disposed;

    /// <param name="options">Provider options. Null uses defaults.</param>
    /// <param name="processRunner">Runs package manager commands. Null uses a system process runner.</param>
    /// <param name="httpClient">HTTP client. Its timeout should be infinite because model pulls stream for a long time. Null creates one.</param>
    public OllamaProvider(OllamaOptions? options = null, IProcessRunner? processRunner = null, HttpClient? httpClient = null)
    {
        _options = options ?? new OllamaOptions();
        _packageManagers = _options.PackageManagers ?? DefaultPackageManagers.Create(processRunner);
        _ownsHttpClient = httpClient is null;
        _http = httpClient ?? new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        _api = new OllamaApiClient(_http, _options.Endpoint);
    }

    public string Id => ProviderId;

    public string DisplayName => "Ollama";

    public OllamaOptions Options => _options;

    public async Task<ProviderStatus> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        var executable = OllamaLocator.Find(_options);
        var version = await _api.TryGetVersionAsync(cancellationToken);
        return new ProviderStatus(Id, executable is not null, executable, version is not null, version, _options.Endpoint);
    }

    public async Task<InstallResult> InstallAsync(CancellationToken cancellationToken = default)
    {
        var existing = OllamaLocator.Find(_options);
        if (existing is not null)
        {
            return new InstallResult(true, null, "Ollama is already installed.", existing);
        }

        var attempts = new List<string>();
        foreach (var manager in _packageManagers)
        {
            if (!manager.IsSupportedOnCurrentPlatform)
            {
                continue;
            }

            if (!_options.PackageIds.TryGetValue(manager.Name, out var packageId))
            {
                continue;
            }

            if (!await manager.IsAvailableAsync(cancellationToken))
            {
                attempts.Add($"{manager.Name} is not available");
                continue;
            }

            ProcessResult result;
            try
            {
                result = await manager.InstallAsync(packageId, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                attempts.Add($"{manager.Name} failed to start: {ex.Message}");
                continue;
            }

            if (!result.Succeeded)
            {
                attempts.Add($"{manager.Name} exited with code {result.ExitCode}: {Shorten(result.StandardError, result.StandardOutput)}");
                continue;
            }

            var installed = OllamaLocator.Find(_options);
            if (installed is not null)
            {
                return new InstallResult(true, manager.Name, $"Installed Ollama with {manager.Name} ({packageId}).", installed);
            }

            attempts.Add($"{manager.Name} reported success but ollama was not found; open a new terminal or set OllamaOptions.ExecutablePath");
        }

        var message = attempts.Count == 0
            ? $"No supported package manager is available on {PlatformInfo.OperatingSystemName}. Install winget (Windows) or Homebrew (macOS/Linux), or install Ollama manually from https://ollama.com/download."
            : "Could not install Ollama: " + string.Join("; ", attempts);
        return new InstallResult(false, null, message, null);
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

            if (_serverProcess is null || _serverProcess.HasExited)
            {
                var executable = OllamaLocator.Find(_options)
                    ?? throw new ProviderNotInstalledException("Ollama is not installed. Call InstallAsync first.");

                try
                {
                    _serverProcess?.Dispose();
                    _serverProcess = OllamaServerProcess.Start(executable, _options.Endpoint, _options.ServerEnvironment);
                }
                catch (Win32Exception ex)
                {
                    throw new ProviderUnavailableException($"Could not start '{executable}': {ex.Message}", ex);
                }
            }

            var deadline = DateTimeOffset.UtcNow + _options.StartupTimeout;
            while (DateTimeOffset.UtcNow < deadline)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (await _api.TryGetVersionAsync(cancellationToken) is not null)
                {
                    return;
                }

                if (_serverProcess.HasExited)
                {
                    throw new ProviderUnavailableException(
                        $"'ollama serve' exited with code {_serverProcess.ExitCodeOrUnknown}. Output: {_serverProcess.RecentOutput}");
                }

                await Task.Delay(250, cancellationToken);
            }

            throw new ProviderUnavailableException($"'ollama serve' did not respond at {_options.Endpoint} within {_options.StartupTimeout}.");
        }
        finally
        {
            _startLock.Release();
        }
    }

    public async Task<IReadOnlyList<LocalModelInfo>> ListModelsAsync(CancellationToken cancellationToken = default)
    {
        await EnsureServerAsync(cancellationToken);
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

    public async IAsyncEnumerable<PullProgress> PullModelAsync(
        string model,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        await EnsureServerAsync(cancellationToken);

        var request = new OllamaPullRequest { Model = model, Stream = true };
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

            yield return new PullProgress(line.Status ?? string.Empty, line.Total, line.Completed);
        }
    }

    public async Task DeleteModelAsync(string model, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        await EnsureServerAsync(cancellationToken);
        await _api.DeleteAsync("api/delete", new OllamaModelRequest { Model = model }, OllamaJsonContext.Default.OllamaModelRequest, cancellationToken);
    }

    /// <summary>
    /// Returns an <see cref="IChatClient"/> for the model. This call does not start the server; call
    /// <see cref="StartAsync"/> or <see cref="LocalAIRuntime.EnsureReadyAsync"/> first.
    /// </summary>
    public IChatClient CreateChatClient(string model)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        return OpenAICompatibleClients.CreateChatClient(OpenAIBase(), apiKey: null, model);
    }

    /// <inheritdoc />
    public IEmbeddingGenerator<string, Embedding<float>> CreateEmbeddingGenerator(string model)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        return OpenAICompatibleClients.CreateEmbeddingGenerator(OpenAIBase(), apiKey: null, model);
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

        _serverProcess?.Dispose();
        _startLock.Dispose();
        if (_ownsHttpClient)
        {
            _http.Dispose();
        }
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

    private static string Shorten(string primary, string fallback)
    {
        var text = string.IsNullOrWhiteSpace(primary) ? fallback : primary;
        text = text.Trim();
        return text.Length > 300 ? text[..300] + "…" : text;
    }
}
