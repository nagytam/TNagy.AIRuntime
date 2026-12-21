using TNagy.AIRuntime.Ollama;
using TNagy.AIRuntime.OpenAICompatible;

namespace TNagy.AIRuntime;

/// <summary>
/// Entry point for managing local AI platforms. Holds the registered providers and prepares them
/// (install, start) before use.
/// </summary>
public sealed class LocalAIRuntime
{
    private readonly Dictionary<string, ILocalModelProvider> _providers;

    public LocalAIRuntime(IEnumerable<ILocalModelProvider> providers)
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
    }

    public static LocalAIRuntimeBuilder CreateBuilder() => new();

    public IReadOnlyCollection<ILocalModelProvider> Providers => _providers.Values.ToArray();

    public ILocalModelProvider GetProvider(string providerId)
    {
        if (_providers.TryGetValue(providerId, out var provider))
        {
            return provider;
        }

        throw new LocalAIException($"No provider with id '{providerId}' is registered.");
    }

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
}

/// <summary>Registers providers. Add built-in platforms, OpenAI-compatible endpoints, or your own <see cref="ILocalModelProvider"/>.</summary>
public sealed class LocalAIRuntimeBuilder
{
    private readonly List<ILocalModelProvider> _providers = [];

    /// <summary>Adds a custom platform, for example a native Windows or macOS offering.</summary>
    public LocalAIRuntimeBuilder AddProvider(ILocalModelProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        _providers.Add(provider);
        return this;
    }

    /// <summary>Adds Ollama, with optional configuration.</summary>
    public LocalAIRuntimeBuilder AddOllama(Action<OllamaOptions>? configure = null)
    {
        var options = new OllamaOptions();
        configure?.Invoke(options);
        return AddProvider(new OllamaProvider(options));
    }

    /// <summary>Adds an OpenAI-compatible endpoint that is already running, for example LM Studio, llama.cpp server or vLLM.</summary>
    public LocalAIRuntimeBuilder AddOpenAICompatible(string id, string displayName, Uri endpoint, string? apiKey = null)
    {
        return AddProvider(new OpenAICompatibleProvider(new OpenAICompatibleOptions(id, displayName, endpoint, apiKey)));
    }

    public LocalAIRuntime Build() => new(_providers);
}
