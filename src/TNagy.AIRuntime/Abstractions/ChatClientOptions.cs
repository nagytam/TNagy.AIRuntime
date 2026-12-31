using Microsoft.Extensions.AI;

namespace TNagy.AIRuntime;

/// <summary>
/// Options for the chat client a provider returns. Null members use the provider's defaults. By default the library does not
/// run tool calls: the application does that. <see cref="RunToolCalls"/> lets the library run them instead.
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

    /// <summary>
    /// Tools the model may call on every request, for example <see cref="Mcp.McpToolSet.Tools"/>. A tool already set on a
    /// request with the same name is not added twice. Null or empty adds no tools.
    /// </summary>
    public IReadOnlyList<AITool>? Tools { get; set; }

    /// <summary>
    /// When true, the library runs the tool calls the model makes and sends the results back, until the model answers
    /// without a tool call. Tools come from <see cref="Tools"/> and from the request. Null or false leaves tool calls to the
    /// application.
    /// </summary>
    public bool? RunToolCalls { get; set; }

    /// <summary>
    /// Skills the model may use. Each request gets a system message that lists the skills, and the skills' tools
    /// (<c>load_skill</c>, <c>read_skill_file</c>). The skills' tools are run by the library, so setting this turns on the
    /// tool loop even when <see cref="RunToolCalls"/> is not set. Null or empty adds nothing.
    /// </summary>
    public TNagy.AIRuntime.Skills.AgentSkills? Skills { get; set; }
}
