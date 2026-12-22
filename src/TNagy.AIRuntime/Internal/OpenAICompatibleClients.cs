using System.ClientModel;
using System.ClientModel.Primitives;
using Microsoft.Extensions.AI;
using OpenAI;

namespace TNagy.AIRuntime.Internal;

/// <summary>Creates Microsoft.Extensions.AI clients for any OpenAI-compatible /v1 endpoint (Ollama, LM Studio, llama.cpp server, vLLM, OpenAI, ...).</summary>
internal static class OpenAICompatibleClients
{
    /// <summary>The key the OpenAI client requires even when the server ignores it.</summary>
    private const string NoKeyPlaceholder = "not-needed";

    /// <param name="baseEndpoint">Base address including the version path.</param>
    /// <param name="apiKey">Static bearer key, or null when none is needed.</param>
    /// <param name="model">Model name.</param>
    /// <param name="http">HTTP client the requests are sent through. Null uses the SDK's transport.</param>
    /// <param name="maxRetries">Retries after a failed request. Null keeps the SDK default.</param>
    /// <param name="keyProvider">Supplies the key for each request. Takes precedence over <paramref name="apiKey"/>.</param>
    public static IChatClient CreateChatClient(
        Uri baseEndpoint,
        string? apiKey,
        string model,
        HttpClient? http = null,
        int? maxRetries = null,
        Func<CancellationToken, ValueTask<string?>>? keyProvider = null) =>
        CreateOpenAIClient(baseEndpoint, apiKey, http, maxRetries, keyProvider).GetChatClient(model).AsIChatClient();

    public static IEmbeddingGenerator<string, Embedding<float>> CreateEmbeddingGenerator(
        Uri baseEndpoint,
        string? apiKey,
        string model,
        HttpClient? http = null,
        int? maxRetries = null,
        Func<CancellationToken, ValueTask<string?>>? keyProvider = null) =>
        CreateOpenAIClient(baseEndpoint, apiKey, http, maxRetries, keyProvider).GetEmbeddingClient(model).AsIEmbeddingGenerator();

    /// <summary>Returns the base address with a trailing slash, for example http://127.0.0.1:11434/v1/.</summary>
    public static Uri NormalizeBase(Uri endpoint)
    {
        var text = endpoint.ToString();
        return new Uri(text.EndsWith('/') ? text : text + "/");
    }


    /// <summary>Returns the key to send: the provider's when set, otherwise the static key. Null when there is none.</summary>
    public static async Task<string?> ResolveKeyAsync(string? apiKey, Func<CancellationToken, ValueTask<string?>>? keyProvider, CancellationToken cancellationToken)
    {
        if (keyProvider is not null)
        {
            return await keyProvider(cancellationToken);
        }

        return string.IsNullOrWhiteSpace(apiKey) ? null : apiKey;
    }

    private static OpenAIClient CreateOpenAIClient(Uri baseEndpoint, string? apiKey, HttpClient? http, int? maxRetries, Func<CancellationToken, ValueTask<string?>>? keyProvider)
    {
        // Local servers ignore the key, but the OpenAI client requires a non-empty one.
        var credential = new ApiKeyCredential(string.IsNullOrWhiteSpace(apiKey) ? NoKeyPlaceholder : apiKey);
        var options = new OpenAIClientOptions { Endpoint = NormalizeBase(baseEndpoint) };
        if (http is not null)
        {
            options.Transport = new HttpClientPipelineTransport(http);
        }

        if (maxRetries is { } retries)
        {
            options.RetryPolicy = new ClientRetryPolicy(retries);
        }

        if (keyProvider is not null)
        {
            // Runs after the SDK's own key header, so the key of this request replaces the placeholder.
            options.AddPolicy(new BearerKeyPolicy(keyProvider), PipelinePosition.PerTry);
        }

        return new OpenAIClient(credential, options);
    }

    /// <summary>Sets the Authorization header from the key provider on every attempt. The key is never logged.</summary>
    private sealed class BearerKeyPolicy(Func<CancellationToken, ValueTask<string?>> keyProvider) : PipelinePolicy
    {
        public override void Process(PipelineMessage message, IReadOnlyList<PipelinePolicy> pipeline, int currentIndex)
        {
            SetKey(message);
            ProcessNext(message, pipeline, currentIndex);
        }

        public override async ValueTask ProcessAsync(PipelineMessage message, IReadOnlyList<PipelinePolicy> pipeline, int currentIndex)
        {
            await SetKeyAsync(message);
            await ProcessNextAsync(message, pipeline, currentIndex);
        }

        private void SetKey(PipelineMessage message) =>
            SetKeyAsync(message).AsTask().GetAwaiter().GetResult();

        private async ValueTask SetKeyAsync(PipelineMessage message)
        {
            // ConfigureAwait(false): SetKey blocks on this task in the synchronous path, so the continuation must not need the caller's context.
            string? key = await keyProvider(message.CancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(key))
            {
                message.Request.Headers.Remove("Authorization");
                return;
            }

            message.Request.Headers.Set("Authorization", "Bearer " + key);
        }
    }
}
