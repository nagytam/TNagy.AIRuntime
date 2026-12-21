using System.ClientModel;
using Microsoft.Extensions.AI;
using OpenAI;

namespace TNagy.AIRuntime.Internal;

/// <summary>Creates Microsoft.Extensions.AI clients for any OpenAI-compatible /v1 endpoint (Ollama, LM Studio, llama.cpp server, vLLM, ...).</summary>
internal static class OpenAICompatibleClients
{
    public static IChatClient CreateChatClient(Uri baseEndpoint, string? apiKey, string model) =>
        CreateOpenAIClient(baseEndpoint, apiKey).GetChatClient(model).AsIChatClient();

    public static IEmbeddingGenerator<string, Embedding<float>> CreateEmbeddingGenerator(Uri baseEndpoint, string? apiKey, string model) =>
        CreateOpenAIClient(baseEndpoint, apiKey).GetEmbeddingClient(model).AsIEmbeddingGenerator();

    /// <summary>Returns the base address with a trailing slash, for example http://127.0.0.1:11434/v1/.</summary>
    public static Uri NormalizeBase(Uri endpoint)
    {
        var text = endpoint.ToString();
        return new Uri(text.EndsWith('/') ? text : text + "/");
    }

    private static OpenAIClient CreateOpenAIClient(Uri baseEndpoint, string? apiKey)
    {
        // Local servers ignore the key, but the OpenAI client requires a non-empty one.
        var credential = new ApiKeyCredential(string.IsNullOrWhiteSpace(apiKey) ? "not-needed" : apiKey);
        return new OpenAIClient(credential, new OpenAIClientOptions { Endpoint = NormalizeBase(baseEndpoint) });
    }
}
