using Microsoft.Extensions.Logging;
using TNagy.AIRuntime.DockerModelRunner;
using TNagy.AIRuntime.Internal;
using TNagy.AIRuntime.Llamafile;
using TNagy.AIRuntime.LlamaCpp;
using TNagy.AIRuntime.MlxLm;
using TNagy.AIRuntime.Ollama;
using TNagy.AIRuntime.OpenAICompatible;

namespace TNagy.AIRuntime;

/// <summary>
/// Entry point for managing local AI platforms. Holds the registered providers, a mutable set of OpenAI-compatible
/// endpoints, and prepares providers (install, start) before use.
/// </summary>
public sealed class LocalAIRuntime : IDisposable
{
    private readonly Dictionary<string, ILocalModelProvider> _providers;
    private readonly ResourceGovernor _governor;
    private bool _disposed;

    /// <param name="providers">Built-in or custom providers. Ids must be unique.</param>
    /// <param name="loggerFactory">Creates the logger of <see cref="OpenAIEndpoints"/>. Null logs nothing.</param>
    /// <param name="limits">Limits summed across all providers. Null means no limits.</param>
    public LocalAIRuntime(IEnumerable<ILocalModelProvider> providers, ILoggerFactory? loggerFactory = null, ResourceLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(providers);
        _providers = new Dictionary<string, ILocalModelProvider>(StringComparer.OrdinalIgnoreCase);
        foreach (var provider in providers)
        {
            if (!_providers.TryAdd(provider.Id, provider))
            {
                throw new ArgumentException($"A provider with id '{provider.Id}' is already registered.", nameof(providers));
            }
        }

        _governor = new ResourceGovernor(limits?.MaxModelMemoryBytes);
        foreach (var provider in _providers.Values)
        {
            if (provider is IGovernedProvider governed)
            {
                governed.AttachGovernor(_governor, provider.Id);
            }
        }

        OpenAIEndpoints = new OpenAIEndpointManager(
            reservedIds: _providers.Keys,
            logger: loggerFactory?.CreateLogger<OpenAIEndpointManager>());
    }

    /// <summary>
    /// Memory of the models loaded through this runtime, summed across all providers, against the limit. Ollama's loaded models
    /// are read from Ollama first, so models that Ollama unloaded by itself are not counted.
    /// </summary>
    public async Task<ModelMemoryUsage> GetModelMemoryUsageAsync(CancellationToken cancellationToken = default)
    {
        foreach (var provider in _providers.Values.OfType<IGovernedProvider>())
        {
            await provider.SyncWithGovernorAsync(cancellationToken);
        }

        return _governor.Snapshot();
    }

    public static LocalAIRuntimeBuilder CreateBuilder() => new();

    /// <summary>
    /// OpenAI-compatible endpoints that can be added, changed and removed at any time. Their providers appear in
    /// <see cref="Providers"/> and <see cref="GetProvider"/>.
    /// </summary>
    public OpenAIEndpointManager OpenAIEndpoints { get; }

    /// <summary>Built-in and custom providers, followed by the OpenAI-compatible endpoints.</summary>
    public IReadOnlyCollection<ILocalModelProvider> Providers => _providers.Values.Concat(OpenAIEndpoints.Providers).ToArray();

    public ILocalModelProvider GetProvider(string providerId)
    {
        if (_providers.TryGetValue(providerId, out var provider))
        {
            return provider;
        }

        return OpenAIEndpoints.TryGetProvider(providerId)
            ?? throw new LocalAIException($"No provider with id '{providerId}' is registered.");
    }

    /// <summary>Returns the provider as <see cref="IModelLifecycle"/>. Throws when the provider does not manage models in memory.</summary>
    public IModelLifecycle GetLifecycle(string providerId) =>
        GetProvider(providerId) as IModelLifecycle
        ?? throw new LocalAIException($"Provider '{providerId}' does not support model lifecycle management.");

    /// <summary>
    /// Makes a provider ready to use: installs it with the local package managers if missing (when
    /// <paramref name="installIfMissing"/> is true) and starts its server.
    /// </summary>
    public async Task<ILocalModelProvider> EnsureReadyAsync(
        string providerId,
        bool installIfMissing = true,
        CancellationToken cancellationToken = default)
    {
        var provider = GetProvider(providerId);
        var status = await provider.GetStatusAsync(cancellationToken);

        if (!status.IsInstalled)
        {
            if (!installIfMissing)
            {
                throw new ProviderNotInstalledException($"{provider.DisplayName} is not installed.");
            }

            var install = await provider.InstallAsync(cancellationToken);
            if (!install.Succeeded)
            {
                throw new ProviderNotInstalledException($"{provider.DisplayName} is not installed and installation failed. {install.Message}");
            }
        }

        await provider.StartAsync(cancellationToken);
        return provider;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        foreach (var provider in _providers.Values.OfType<IDisposable>())
        {
            provider.Dispose();
        }

        OpenAIEndpoints.Dispose();
    }
}

/// <summary>Registers providers. Add built-in platforms, OpenAI-compatible endpoints, or your own <see cref="ILocalModelProvider"/>.</summary>
public sealed class LocalAIRuntimeBuilder
{
    private readonly List<Func<ILoggerFactory?, ILocalModelProvider>> _providers = [];
    private readonly List<OpenAICompatibleOptions> _endpoints = [];
    private ILoggerFactory? _loggerFactory;
    private ResourceLimits? _limits;

    /// <summary>
    /// Sets the logger factory for the built-in providers that have no logger in their options, and for the endpoint manager.
    /// </summary>
    public LocalAIRuntimeBuilder WithLoggerFactory(ILoggerFactory loggerFactory)
    {
        _loggerFactory = loggerFactory ?? throw new ArgumentNullException(nameof(loggerFactory));
        return this;
    }

    /// <summary>Sets limits that apply to all providers together, for example the memory of all models loaded at once.</summary>
    public LocalAIRuntimeBuilder WithResourceLimits(Action<ResourceLimits> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var limits = new ResourceLimits();
        configure(limits);
        _limits = limits;
        return this;
    }

    /// <summary>Adds a custom platform, for example a native Windows or macOS offering.</summary>
    public LocalAIRuntimeBuilder AddProvider(ILocalModelProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        _providers.Add(_ => provider);
        return this;
    }

    /// <summary>Adds Ollama, with optional configuration.</summary>
    public LocalAIRuntimeBuilder AddOllama(Action<OllamaOptions>? configure = null)
    {
        var options = new OllamaOptions();
        configure?.Invoke(options);
        _providers.Add(factory => new OllamaProvider(options, logger: options.Logger ?? factory?.CreateLogger<OllamaProvider>()));
        return this;
    }

    /// <summary>Adds llama.cpp (llama-server), with optional configuration.</summary>
    public LocalAIRuntimeBuilder AddLlamaCpp(Action<LlamaCppOptions>? configure = null)
    {
        var options = new LlamaCppOptions();
        configure?.Invoke(options);
        _providers.Add(factory => new LlamaCppProvider(options, logger: options.Logger ?? factory?.CreateLogger<LlamaCppProvider>()));
        return this;
    }

    /// <summary>Adds llamafile (a single executable that serves GGUF models), with optional configuration.</summary>
    public LocalAIRuntimeBuilder AddLlamafile(Action<LlamafileOptions>? configure = null)
    {
        var options = new LlamafileOptions();
        configure?.Invoke(options);
        _providers.Add(factory => new LlamafileProvider(options, logger: options.Logger ?? factory?.CreateLogger<LlamafileProvider>()));
        return this;
    }

    /// <summary>Adds mlx-lm, which runs MLX models on Apple silicon Macs, with optional configuration.</summary>
    public LocalAIRuntimeBuilder AddMlxLm(Action<MlxLmOptions>? configure = null)
    {
        var options = new MlxLmOptions();
        configure?.Invoke(options);
        _providers.Add(factory => new MlxLmProvider(options, logger: options.Logger ?? factory?.CreateLogger<MlxLmProvider>()));
        return this;
    }

    /// <summary>Adds Docker Model Runner (Docker Desktop and Docker Engine), with optional configuration.</summary>
    public LocalAIRuntimeBuilder AddDockerModelRunner(Action<DockerModelRunnerOptions>? configure = null)
    {
        var options = new DockerModelRunnerOptions();
        configure?.Invoke(options);
        _providers.Add(factory => new DockerModelRunnerProvider(options, logger: options.Logger ?? factory?.CreateLogger<DockerModelRunnerProvider>()));
        return this;
    }

    /// <summary>Adds an OpenAI-compatible endpoint that is already running, for example LM Studio, llama.cpp server or vLLM.</summary>
    public LocalAIRuntimeBuilder AddOpenAICompatible(string id, string displayName, Uri endpoint, string? apiKey = null)
    {
        return AddOpenAIEndpoint(new OpenAICompatibleOptions(id, displayName, endpoint, apiKey));
    }

    /// <summary>
    /// Adds OpenAI itself, at https://api.openai.com/v1/, with its key. To read the key at call time instead (from a secret store, say),
    /// use <see cref="AddOpenAIEndpoint"/> with <see cref="OpenAICompatibleOptions.ApiKeyProvider"/>.
    /// </summary>
    public LocalAIRuntimeBuilder AddOpenAI(string? apiKey = null)
    {
        return AddOpenAIEndpoint(new OpenAICompatibleOptions("openai", "OpenAI", new Uri("https://api.openai.com/v1/"), apiKey));
    }

    /// <summary>
    /// Adds Microsoft Foundry through its OpenAI-compatible API, with id "foundry". The endpoint is the resource's API base,
    /// for example https://my-resource.services.ai.azure.com/openai/v1/. Authenticate with <paramref name="apiKey"/>, or pass
    /// <paramref name="tokenProvider"/> to supply a Microsoft Entra ID access token (scope https://ai.azure.com/.default) for each request.
    /// </summary>
    public LocalAIRuntimeBuilder AddMicrosoftFoundry(Uri endpoint, string? apiKey = null, Func<CancellationToken, ValueTask<string?>>? tokenProvider = null)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        return AddOpenAIEndpoint(new OpenAICompatibleOptions(FoundryProviderId, "Microsoft Foundry", endpoint, apiKey)
        {
            ApiKeyProvider = tokenProvider,
        });
    }

    /// <summary>The id under which <see cref="AddMicrosoftFoundry"/> registers Microsoft Foundry.</summary>
    public const string FoundryProviderId = "foundry";

    /// <summary>Adds an OpenAI-compatible endpoint. More can be added and changed on the runtime later through <see cref="LocalAIRuntime.OpenAIEndpoints"/>.</summary>
    public LocalAIRuntimeBuilder AddOpenAIEndpoint(OpenAICompatibleOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _endpoints.Add(options);
        return this;
    }

    public LocalAIRuntime Build()
    {
        var providers = _providers.Select(create => create(_loggerFactory)).ToList();
        var runtime = new LocalAIRuntime(providers, _loggerFactory, _limits);
        foreach (var endpoint in _endpoints)
        {
            runtime.OpenAIEndpoints.Add(endpoint);
        }

        return runtime;
    }
}
