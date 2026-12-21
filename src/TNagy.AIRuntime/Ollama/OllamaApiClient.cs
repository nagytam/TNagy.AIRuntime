using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace TNagy.AIRuntime.Ollama;

/// <summary>Thin HTTP client for the Ollama management API (version, models, running models, pull, delete, generate).</summary>
internal sealed class OllamaApiClient
{
    private readonly HttpClient _http;
    private readonly Uri _endpoint;

    public OllamaApiClient(HttpClient http, Uri endpoint)
    {
        _http = http;
        _endpoint = endpoint;
    }

    /// <summary>Returns the server version, or null if the server does not respond.</summary>
    public async Task<string?> TryGetVersionAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(2));

            using var response = await _http.GetAsync(Url("api/version"), timeout.Token);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            var dto = await response.Content.ReadFromJsonAsync(OllamaJsonContext.Default.OllamaVersionResponse, timeout.Token);
            return dto?.Version;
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

    public async Task<List<OllamaModelEntry>> GetModelsAsync(CancellationToken cancellationToken)
    {
        using var response = await _http.GetAsync(Url("api/tags"), cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        var dto = await response.Content.ReadFromJsonAsync(OllamaJsonContext.Default.OllamaTagsResponse, cancellationToken);
        return dto?.Models ?? [];
    }

    public async Task<List<OllamaRunningModel>> GetRunningModelsAsync(CancellationToken cancellationToken)
    {
        using var response = await _http.GetAsync(Url("api/ps"), cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        var dto = await response.Content.ReadFromJsonAsync(OllamaJsonContext.Default.OllamaPsResponse, cancellationToken);
        return dto?.Models ?? [];
    }

    public async Task DeleteAsync<TRequest>(string path, TRequest body, JsonTypeInfo<TRequest> requestInfo, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Delete, Url(path))
        {
            Content = JsonContent.Create(body, requestInfo),
        };
        using var response = await _http.SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    /// <summary>Posts a request and yields each newline-delimited JSON object from the response.</summary>
    public async IAsyncEnumerable<TResponse> PostStreamAsync<TRequest, TResponse>(
        string path,
        TRequest body,
        JsonTypeInfo<TRequest> requestInfo,
        JsonTypeInfo<TResponse> responseInfo,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Url(path))
        {
            Content = JsonContent.Create(body, requestInfo),
        };
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var reader = new StreamReader(stream);

        while (await reader.ReadLineAsync(cancellationToken) is { } line)
        {
            if (line.Length == 0)
            {
                continue;
            }

            var item = JsonSerializer.Deserialize(line, responseInfo);
            if (item is not null)
            {
                yield return item;
            }
        }
    }

    private Uri Url(string path) => new(_endpoint, path);

    private static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        var message = body;
        try
        {
            var error = JsonSerializer.Deserialize(body, OllamaJsonContext.Default.OllamaErrorResponse);
            if (!string.IsNullOrEmpty(error?.Error))
            {
                message = error.Error;
            }
        }
        catch (JsonException)
        {
            // Not JSON; keep the raw body.
        }

        throw new LocalAIException($"Ollama request failed ({(int)response.StatusCode}): {message}");
    }
}
