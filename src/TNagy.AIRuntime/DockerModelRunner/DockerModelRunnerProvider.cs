using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using TNagy.AIRuntime.OpenAICompatible;

namespace TNagy.AIRuntime.DockerModelRunner;

/// <summary>Options for the Docker Model Runner provider.</summary>
public sealed class DockerModelRunnerOptions
{
    /// <summary>
    /// OpenAI-compatible base address of the runner on the host. Docker Desktop serves it on port 12434 when host TCP access is on
    /// (Settings &gt; AI, or <c>docker desktop enable model-runner --tcp 12434</c>).
    /// </summary>
    public Uri Endpoint { get; set; } = new("http://localhost:12434/engines/v1/");

    /// <summary>Optional explicit path to the docker CLI. When null it is searched on PATH and in known install locations.</summary>
    public string? ExecutablePath { get; set; }

    /// <summary>Timeout for the status and model list requests.</summary>
    public TimeSpan ProbeTimeout { get; set; } = TimeSpan.FromSeconds(3);

    /// <summary>How long <see cref="DockerModelRunnerProvider.StartAsync"/> waits for the runner's API after starting the runner.</summary>
    public TimeSpan StartupTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Logger for installation, start and model operations. Null logs nothing.</summary>
    public ILogger? Logger { get; set; }
}

/// <summary>
/// Docker Model Runner, the model server built into Docker Desktop and Docker Engine. Models are OCI artifacts such as
/// <c>ai/smollm2</c>, pulled with <c>docker model pull</c>. Chat and embeddings go through its OpenAI-compatible API.
/// Docker manages model loading and unloading itself, so this provider does not implement <see cref="IModelLifecycle"/>.
/// </summary>
public sealed class DockerModelRunnerProvider : ILocalModelProvider, IDisposable
{
    public const string ProviderId = "docker-model-runner";

    private readonly DockerModelRunnerOptions _options;
    private readonly IProcessRunner _runner;
    private readonly OpenAICompatibleProvider _api;
    private readonly ILogger _logger;

    /// <param name="options">Endpoint and docker CLI settings. Null uses defaults.</param>
    /// <param name="processRunner">Runs the docker CLI. Null uses a system process runner.</param>
    /// <param name="httpClient">HTTP client for the API. Null creates one owned by this provider.</param>
    /// <param name="logger">Logger. Null uses <see cref="DockerModelRunnerOptions.Logger"/>, then nothing is logged.</param>
    public DockerModelRunnerProvider(
        DockerModelRunnerOptions? options = null,
        IProcessRunner? processRunner = null,
        HttpClient? httpClient = null,
        ILogger? logger = null)
    {
        _options = options ?? new DockerModelRunnerOptions();
        _runner = processRunner ?? new SystemProcessRunner();
        _logger = logger ?? _options.Logger ?? NullLogger.Instance;
        _api = new OpenAICompatibleProvider(
            new OpenAICompatibleOptions(ProviderId, DisplayName, _options.Endpoint) { ProbeTimeout = _options.ProbeTimeout },
            httpClient);
    }

    public string Id => ProviderId;

    public string DisplayName => "Docker Model Runner";

    public DockerModelRunnerOptions Options => _options;

    /// <summary>Installed means the docker CLI is found. Running means the runner's API answers at the endpoint.</summary>
    public async Task<ProviderStatus> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        var docker = FindDocker();
        var running = (await _api.GetStatusAsync(cancellationToken)).IsRunning;
        return new ProviderStatus(Id, docker is not null, docker, running, Version: null, _options.Endpoint);
    }

    /// <summary>
    /// Runs <c>docker model install-runner</c> when the docker CLI is present. Docker Desktop (Windows, macOS) and the Docker
    /// Engine packages (Linux) are not installed by this library; their setup is described in the failure message.
    /// </summary>
    public async Task<InstallResult> InstallAsync(CancellationToken cancellationToken = default)
    {
        var docker = FindDocker();
        if (docker is null)
        {
            return new InstallResult(false, null,
                "Docker is not installed. Install Docker Desktop (Windows, macOS) or Docker Engine (Linux), then enable Model Runner " +
                "in Settings > AI, or run 'docker desktop enable model-runner --tcp 12434'.", null);
        }

        if (await _api.GetStatusAsync(cancellationToken) is { IsRunning: true })
        {
            return new InstallResult(true, "docker", "Docker Model Runner is already running.", docker);
        }

        var result = await _runner.RunAsync(docker, ["model", "install-runner"], cancellationToken);
        if (!result.Succeeded)
        {
            _logger.LogWarning("docker model install-runner exited with code {ExitCode}", result.ExitCode);
            return new InstallResult(false, "docker",
                $"'docker model install-runner' failed with exit code {result.ExitCode}: {Shorten(result.StandardError, result.StandardOutput)}",
                docker);
        }

        return new InstallResult(true, "docker", "Installed Docker Model Runner.", docker);
    }

    /// <summary>
    /// Makes sure the runner answers. When it does not, runs <c>docker model start-runner</c> and waits up to
    /// <see cref="DockerModelRunnerOptions.StartupTimeout"/> for the API, which may come up a moment after the command returns.
    /// </summary>
    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        if (await _api.GetStatusAsync(cancellationToken) is { IsRunning: true })
        {
            return;
        }

        var docker = FindDocker()
            ?? throw new ProviderNotInstalledException("Docker is not installed, so Docker Model Runner cannot be started.");

        var result = await _runner.RunAsync(docker, ["model", "start-runner"], cancellationToken);
        if (!result.Succeeded)
        {
            throw new ProviderUnavailableException(
                $"Docker Model Runner is not reachable at {_options.Endpoint} and 'docker model start-runner' failed: " +
                Shorten(result.StandardError, result.StandardOutput));
        }

        var deadline = DateTimeOffset.UtcNow + _options.StartupTimeout;
        while (true)
        {
            if (await _api.GetStatusAsync(cancellationToken) is { IsRunning: true })
            {
                return;
            }

            if (DateTimeOffset.UtcNow >= deadline)
            {
                throw new ProviderUnavailableException(
                    $"Docker Model Runner did not answer at {_options.Endpoint} within {_options.StartupTimeout} after 'docker model start-runner'.");
            }

            await Task.Delay(TimeSpan.FromMilliseconds(250), cancellationToken);
        }
    }

    public Task<IReadOnlyList<LocalModelInfo>> ListModelsAsync(CancellationToken cancellationToken = default) =>
        _api.ListModelsAsync(cancellationToken);

    /// <summary>Pulls a model with <c>docker model pull</c>. The CLI reports no byte counts, so progress is only "pulling" and "success".</summary>
    public async IAsyncEnumerable<PullProgress> PullModelAsync(
        string model,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        var docker = FindDocker()
            ?? throw new ProviderNotInstalledException("Docker is not installed, so models cannot be pulled.");

        yield return new PullProgress("pulling", null, null);
        var result = await _runner.RunAsync(docker, ["model", "pull", model], cancellationToken);
        if (!result.Succeeded)
        {
            throw new LocalAIException($"'docker model pull {model}' failed: {Shorten(result.StandardError, result.StandardOutput)}");
        }

        _logger.LogInformation("Pulled model {Model}", model);
        yield return new PullProgress("success", null, null);
    }

    public async Task DeleteModelAsync(string model, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        var docker = FindDocker()
            ?? throw new ProviderNotInstalledException("Docker is not installed, so models cannot be removed.");

        var result = await _runner.RunAsync(docker, ["model", "rm", model], cancellationToken);
        if (!result.Succeeded)
        {
            throw new LocalAIException($"'docker model rm {model}' failed: {Shorten(result.StandardError, result.StandardOutput)}");
        }

        _logger.LogInformation("Deleted model {Model}", model);
    }

    public IChatClient CreateChatClient(string model, ChatClientOptions? options = null) =>
        _api.CreateChatClient(model, options);

    public IEmbeddingGenerator<string, Embedding<float>> CreateEmbeddingGenerator(string model) =>
        _api.CreateEmbeddingGenerator(model);

    public void Dispose() => _api.Dispose();

    private string? FindDocker()
    {
        if (!string.IsNullOrWhiteSpace(_options.ExecutablePath))
        {
            return File.Exists(_options.ExecutablePath) ? Path.GetFullPath(_options.ExecutablePath) : null;
        }

        return ExecutableLocator.FindOnPath("docker") ?? ExecutableLocator.FindFirst(KnownDockerLocations());
    }

    private static IEnumerable<string> KnownDockerLocations()
    {
        if (PlatformInfo.IsWindows)
        {
            yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Docker", "Docker", "resources", "bin", "docker.exe");
        }
        else if (PlatformInfo.IsMacOS)
        {
            yield return "/usr/local/bin/docker";
            yield return "/opt/homebrew/bin/docker";
            yield return "/Applications/Docker.app/Contents/Resources/bin/docker";
        }
        else
        {
            yield return "/usr/bin/docker";
            yield return "/usr/local/bin/docker";
        }
    }

    private static string Shorten(string primary, string fallback)
    {
        var text = (string.IsNullOrWhiteSpace(primary) ? fallback : primary).Trim();
        return text.Length > 300 ? text[..300] + "..." : text;
    }
}
