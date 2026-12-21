using Microsoft.Extensions.AI;

namespace TNagy.AIRuntime;

/// <summary>
/// Options for the chat client a provider returns. Null members use the provider's defaults. The library never runs tool
/// calls: the application does that, and these options only decide how requests are sent.
/// </summary>
public sealed class ChatClientOptions
{
    /// <summary>
    /// How much the model reasons before it answers, sent as the request's reasoning effort. Null leaves the choice to the server.
    /// <see cref="ReasoningEffort.None"/> stops reasoning models from spending a long time on chain-of-thought.
    /// </summary>
    public ReasoningEffort? ReasoningEffort { get; set; }

    /// <summary>
    /// Retries after a failed request. Null uses no retries for loopback endpoints, because a local model that is still
    /// loading answers with an error at once, and the SDK default for other endpoints.
    /// </summary>
    public int? MaxRetries { get; set; }

    /// <summary>
    /// When a request that has tools is refused with HTTP 400 or 500, send it again without tools, so the answer still comes
    /// (without tool calling). Some model templates cannot render tool definitions, and a long tool list can exceed the server's
    /// context length. Null is true for Ollama and false for other endpoints.
    /// </summary>
    public bool? RetryWithoutToolsOnServerError { get; set; }
}
