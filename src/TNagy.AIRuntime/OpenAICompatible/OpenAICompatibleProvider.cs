using System.Text.Json;
using Microsoft.Extensions.AI;
using TNagy.AIRuntime.Internal;

namespace TNagy.AIRuntime.OpenAICompatible;

/// <summary>Configuration for an OpenAI-compatible endpoint.</summary>
public sealed class OpenAICompatibleOptions
{
    /// <param name="id">Unique provider id, for example "lmstudio".</param>
    /// <param name="displayName">Name shown to users.</param>
    /// <param name="endpoint">Base address including the version path, for example http://localhost:1234/v1.</param>
    /// <param name="apiKey">Optional bearer key. Local servers usually ignore it.</param>
    public OpenAICompatibleOptions(string id, string displayName, Uri endpoint, string? apiKey = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(displayName);
        ArgumentNullException.ThrowIfNull(endpoint);
        Id = id;
        DisplayName = displayName;
        Endpoint = endpoint;
        ApiKey = apiKey;
    }

    public string Id { get; }

    public string DisplayName { get; }

    public Uri Endpoint { get; }

    public string? ApiKey { get; }

    /// <summary>Timeout for the status and model list requests.</summary>
    public TimeSpan ProbeTimeout { get; set; } = TimeSpan.FromSeconds(3);
}

/// <summary>
/// Provider for any OpenAI-compatible server that is already running. It can list models and provides chat
/// and embedding clients. It cannot install, start or download models, because those belong to the server.
/// </summary>
public sealed class OpenAICompatibleProvider : ILocalModelProvider, IDisposable
{
    private readonly OpenAICompatibleOptions _options;
    private readonly HttpClient _http;
    private readonly bool _ownsHttpClient;

    public OpenAICompatibleProvider(OpenAICompatibleOptions options, HttpClient? httpClient = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _ownsHttpClient = httpClient is null;
        _http = httpClient ?? new HttpClient();
    }

    public string Id => _options.Id;

    public string DisplayName => _options.DisplayName;

    public async Task<ProviderStatus> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        var reachable = await TryListModelIdsAsync(cancellationToken) is not null;
        return new ProviderStatus(Id, IsInstalled: true, ExecutablePath: null, IsRunning: reachable, Version: null, Endpoint: _options.Endpoint);
    }

    public async Task<InstallResult> InstallAsync(CancellationToken cancellationToken = default)
    {
        if (await TryListModelIdsAsync(cancellationToken) is not null)
        {
            return new InstallResult(true, null, $"{DisplayName} is reachable at {_options.Endpoint}.", null);
        }

        return new InstallResult(false, null,
            $"{DisplayName} is an OpenAI-compatible server at {_options.Endpoint} that this library does not install. Start it yourself.", null);
    }

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        if (await TryListModelIdsAsync(cancellationToken) is null)
        {
            throw new ProviderUnavailableException($"{DisplayName} is not reachable at {_options.Endpoint}.");
        }
    }

    public async Task<IReadOnlyList<LocalModelInfo>> ListModelsAsync(CancellationToken cancellationToken = default)
    {
        var ids = await TryListModelIdsAsync(cancellationToken, throwOnFailure: true);
        return ids!.Select(id => new LocalModelInfo(id, 0, null, null, null, null, null)).ToList();
    }

    public IAsyncEnumerable<PullProgress> PullModelAsync(string model, CancellationToken cancellationToken = default) =>
        throw new LocalAIException($"{DisplayName} does not support downloading models through this library. Load '{model}' in the server itself.");

    public Task DeleteModelAsync(string model, CancellationToken cancellationToken = default) =>
        Task.FromException(new LocalAIException($"{DisplayName} does not support deleting models through this library."));

    public IChatClient CreateChatClient(string model)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        return OpenAICompatibleClients.CreateChatClient(_options.Endpoint, _options.ApiKey, model);
    }

    public IEmbeddingGenerator<string, Embedding<float>> CreateEmbeddingGenerator(string model)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        return OpenAICompatibleClients.CreateEmbeddingGenerator(_options.Endpoint, _options.ApiKey, model);
    }

    public void Dispose()
    {
        if (_ownsHttpClient)
        {
            _http.Dispose();
        }
    }

    /// <summary>Calls GET {endpoint}/models. Returns null when the server is unreachable.</summary>
    private async Task<List<string>?> TryListModelIdsAsync(CancellationToken cancellationToken, bool throwOnFailure = false)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(_options.ProbeTimeout);

            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(OpenAICompatibleClients.NormalizeBase(_options.Endpoint), "models"));
            if (!string.IsNullOrWhiteSpace(_options.ApiKey))
            {
                request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _options.ApiKey);
            }

            using var response = await _http.SendAsync(request, timeout.Token);
            if (!response.IsSuccessStatusCode)
            {
                return ThrowOrNull(throwOnFailure, $"{DisplayName} returned HTTP {(int)response.StatusCode} for the model list.");
            }

            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(timeout.Token));
            var ids = new List<string>();
            if (document.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in data.EnumerateArray())
                {
                    if (item.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String)
                    {
                        ids.Add(id.GetString()!);
                    }
                }
            }

            return ids;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return ThrowOrNull(throwOnFailure, $"{DisplayName} is not reachable at {_options.Endpoint}: {ex.Message}");
        }
    }

    private static List<string>? ThrowOrNull(bool throwOnFailure, string message)
    {
        if (throwOnFailure)
        {
            throw new ProviderUnavailableException(message);
        }

        return null;
    }
}
