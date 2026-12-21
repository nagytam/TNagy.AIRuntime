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

    /// <summary>
    /// Supplies the bearer key for each request, for example from a secret store or an environment variable read at
    /// call time. Takes precedence over <see cref="ApiKey"/>. The key is never stored or logged by this library.
    /// </summary>
    public Func<CancellationToken, ValueTask<string?>>? ApiKeyProvider { get; set; }

    /// <summary>Timeout for the status and model list requests.</summary>
    public TimeSpan ProbeTimeout { get; set; } = TimeSpan.FromSeconds(3);
}

/// <summary>
/// Provider for any OpenAI-compatible server that is already running. It can list models and provides chat
/// and embedding clients. It cannot install, start or download models, because those belong to the server.
/// </summary>
public sealed class OpenAICompatibleProvider : ILocalModelProvider, IDisposable
{
    private const int MaxErrorDetailLength = 300;

    private readonly OpenAICompatibleOptions _options;
    private readonly HttpClient _http;
    private readonly bool _ownsHttpClient;

    /// <param name="options">Endpoint, key and timeouts.</param>
    /// <param name="httpClient">HTTP client for the model list and the chat and embedding requests. Null creates one owned by this provider.</param>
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
        var reachable = await TryListModelsAsync(cancellationToken) is not null;
        return new ProviderStatus(Id, IsInstalled: true, ExecutablePath: null, IsRunning: reachable, Version: null, Endpoint: _options.Endpoint);
    }

    public async Task<InstallResult> InstallAsync(CancellationToken cancellationToken = default)
    {
        if (await TryListModelsAsync(cancellationToken) is not null)
        {
            return new InstallResult(true, null, $"{DisplayName} is reachable at {_options.Endpoint}.", null);
        }

        return new InstallResult(false, null,
            $"{DisplayName} is an OpenAI-compatible server at {_options.Endpoint} that this library does not install. Start it yourself.", null);
    }

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        if (await TryListModelsAsync(cancellationToken) is null)
        {
            throw new ProviderUnavailableException($"{DisplayName} is not reachable at {_options.Endpoint}.");
        }
    }

    public async Task<IReadOnlyList<LocalModelInfo>> ListModelsAsync(CancellationToken cancellationToken = default)
    {
        var models = await TryListModelsAsync(cancellationToken, throwOnFailure: true);
        return models!;
    }

    public IAsyncEnumerable<PullProgress> PullModelAsync(string model, CancellationToken cancellationToken = default) =>
        throw new LocalAIException($"{DisplayName} does not support downloading models through this library. Load '{model}' in the server itself.");

    public Task DeleteModelAsync(string model, CancellationToken cancellationToken = default) =>
        Task.FromException(new LocalAIException($"{DisplayName} does not support deleting models through this library."));

    public IChatClient CreateChatClient(string model, ChatClientOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        var maxRetries = ChatClientPipeline.ResolveMaxRetries(options, _options.Endpoint);
        var inner = OpenAICompatibleClients.CreateChatClient(
            _options.Endpoint, _options.ApiKey, model, _http, maxRetries, _options.ApiKeyProvider);
        return ChatClientPipeline.Decorate(inner, options, fallbackByDefault: false);
    }

    public IEmbeddingGenerator<string, Embedding<float>> CreateEmbeddingGenerator(string model)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        return OpenAICompatibleClients.CreateEmbeddingGenerator(
            _options.Endpoint, _options.ApiKey, model, _http, ChatClientPipeline.ResolveMaxRetries(null, _options.Endpoint), _options.ApiKeyProvider);
    }

    public void Dispose()
    {
        if (_ownsHttpClient)
        {
            _http.Dispose();
        }
    }

    /// <summary>
    /// Calls GET {endpoint}/models. Returns null when the server is unreachable. Ollama adds a "details" object to each entry
    /// (family, parameter size, quantization); other servers leave it out, and then the fields stay null.
    /// </summary>
    private async Task<List<LocalModelInfo>?> TryListModelsAsync(CancellationToken cancellationToken, bool throwOnFailure = false)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(_options.ProbeTimeout);

            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(OpenAICompatibleClients.NormalizeBase(_options.Endpoint), "models"));
            var key = await OpenAICompatibleClients.ResolveKeyAsync(_options.ApiKey, _options.ApiKeyProvider, timeout.Token);
            if (!string.IsNullOrWhiteSpace(key))
            {
                request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", key);
            }

            using var response = await _http.SendAsync(request, timeout.Token);
            var body = await response.Content.ReadAsStringAsync(timeout.Token);
            if (!response.IsSuccessStatusCode)
            {
                var detail = ErrorDetail(body);
                return ThrowOrNull(throwOnFailure,
                    $"{DisplayName} returned HTTP {(int)response.StatusCode} for the model list" + (detail is null ? "." : $": {detail}"));
            }

            using var document = JsonDocument.Parse(body);
            var models = new List<LocalModelInfo>();
            if (document.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in data.EnumerateArray())
                {
                    if (item.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String)
                    {
                        models.Add(ReadModel(id.GetString()!, item));
                    }
                }
            }

            return models;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return ThrowOrNull(throwOnFailure, $"{DisplayName} is not reachable at {_options.Endpoint}: {ex.Message}");
        }
    }

    private static LocalModelInfo ReadModel(string id, JsonElement item)
    {
        string? family = null, parameterSize = null, quantization = null;
        if (item.TryGetProperty("details", out var details) && details.ValueKind == JsonValueKind.Object)
        {
            family = ReadString(details, "family");
            parameterSize = ReadString(details, "parameter_size");
            quantization = ReadString(details, "quantization_level");
        }

        return new LocalModelInfo(id, 0, null, null, family, parameterSize, quantization);
    }

    private static string? ReadString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>
    /// The message of an error body: Ollama's {"error":"..."} or the OpenAI form {"error":{"message":"..."}}. Other bodies are
    /// used as they are, cut short so that an HTML error page does not end up in the exception message.
    /// </summary>
    private static string? ErrorDetail(string body)
    {
        string? message;
        try
        {
            using var document = JsonDocument.Parse(body);
            if (!document.RootElement.TryGetProperty("error", out var error))
            {
                message = body;
            }
            else
            {
                message = error.ValueKind == JsonValueKind.String ? error.GetString() : ReadString(error, "message");
            }
        }
        catch (JsonException)
        {
            message = body;
        }

        message = message?.Trim();
        if (string.IsNullOrEmpty(message))
        {
            return null;
        }

        return message.Length <= MaxErrorDetailLength ? message : message[..MaxErrorDetailLength] + "...";
    }

    private static List<LocalModelInfo>? ThrowOrNull(bool throwOnFailure, string message)
    {
        if (throwOnFailure)
        {
            throw new ProviderUnavailableException(message);
        }

        return null;
    }
}
