using System.ClientModel;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;
using TNagy.AIRuntime.Skills;

namespace TNagy.AIRuntime.Internal;

/// <summary>Applies <see cref="ChatClientOptions"/> to an inner chat client, and resolves the defaults that depend on the endpoint.</summary>
internal static class ChatClientPipeline
{
    /// <summary>Retry count for the SDK's client: explicit, none for a loopback server, otherwise the SDK default (null).</summary>
    public static int? ResolveMaxRetries(ChatClientOptions? options, Uri endpoint)
    {
        if (options?.MaxRetries is { } configured)
        {
            return configured;
        }

        return endpoint.IsLoopback ? 0 : null;
    }

    /// <summary>
    /// Wraps the inner client with the tool fallback, the tool list, the tool loop and the reasoning effort. The tool loop is
    /// added only when <see cref="ChatClientOptions.RunToolCalls"/> is true; otherwise tool calls stay with the application.
    /// </summary>
    /// <param name="inner">The client that sends the requests.</param>
    /// <param name="options">The caller's options. Null uses the defaults.</param>
    /// <param name="fallbackByDefault">The fallback default for the provider when the options do not say (true for Ollama).</param>
    public static IChatClient Decorate(IChatClient inner, ChatClientOptions? options, bool fallbackByDefault)
    {
        bool fallback = options?.RetryWithoutToolsOnServerError ?? fallbackByDefault;
        IChatClient client = fallback ? new ToolFallbackChatClient(inner) : inner;

        // The skills' tools are run by the library, so the tool loop is on whenever skills are set.
        AgentSkills? skills = options?.Skills is { Skills.Count: > 0 } configuredSkills ? configuredSkills : null;
        if (options?.RunToolCalls == true || skills is not null)
        {
            client = new FunctionInvokingChatClient(client);
        }

        // Outermost, so the tool loop sees the tools in the request options and can run them.
        IReadOnlyList<AITool> tools = ConfiguredTools(options, skills);
        if (tools.Count > 0)
        {
            client = new ToolDeclarationChatClient(client, tools);
        }

        if (skills is not null)
        {
            client = new SkillInstructionsChatClient(client, skills.Instructions);
        }

        if (options?.ReasoningEffort is { } effort)
        {
            // An effort set on a single request wins over the one configured here.
            return client.AsBuilder()
                .ConfigureOptions(chatOptions => chatOptions.Reasoning ??= new ReasoningOptions { Effort = effort })
                .Build();
        }

        return client;
    }

    private static IReadOnlyList<AITool> ConfiguredTools(ChatClientOptions? options, AgentSkills? skills)
    {
        var tools = new List<AITool>();
        if (options?.Tools is { } configured)
        {
            tools.AddRange(configured);
        }

        if (skills is not null)
        {
            tools.AddRange(skills.Tools);
        }

        return tools;
    }

    /// <summary>Adds the skills' system message to the start of each request. The caller's messages are not changed.</summary>
    internal sealed class SkillInstructionsChatClient(IChatClient inner, string instructions) : DelegatingChatClient(inner)
    {
        public override Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default) =>
            base.GetResponseAsync(WithInstructions(messages), options, cancellationToken);

        public override IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default) =>
            base.GetStreamingResponseAsync(WithInstructions(messages), options, cancellationToken);

        private IEnumerable<ChatMessage> WithInstructions(IEnumerable<ChatMessage> messages) =>
            new[] { new ChatMessage(ChatRole.System, instructions) }.Concat(messages);
    }

    /// <summary>
    /// Adds the configured tools to each request, unless the request already has a tool with the same name. The request's own
    /// options are not changed.
    /// </summary>
    internal sealed class ToolDeclarationChatClient(IChatClient inner, IReadOnlyList<AITool> tools) : DelegatingChatClient(inner)
    {
        public override Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default) =>
            base.GetResponseAsync(messages, WithTools(options), cancellationToken);

        public override IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default) =>
            base.GetStreamingResponseAsync(messages, WithTools(options), cancellationToken);

        private ChatOptions WithTools(ChatOptions? options)
        {
            ChatOptions merged = options?.Clone() ?? new ChatOptions();
            var list = merged.Tools is null ? new List<AITool>() : new List<AITool>(merged.Tools);
            var names = new HashSet<string>(list.Select(t => t.Name), StringComparer.Ordinal);
            foreach (AITool tool in tools)
            {
                if (names.Add(tool.Name))
                {
                    list.Add(tool);
                }
            }

            merged.Tools = list;
            return merged;
        }
    }

    /// <summary>
    /// Sends a request again without tools when the server refuses it with 400 or 500 while tools are attached.
    /// Two Ollama refusals are answered this way:
    /// 500: some model templates (for example qwen3.5 at the time of writing) fail to render tool definitions.
    /// 400: the tool definitions push the prompt past the server's context length (Ollama's default is 4096 tokens, and the
    /// OpenAI-compatible endpoint cannot raise it per request), so even a short message is refused.
    /// The streaming path gets the same fallback. The refusal arrives on the first read, before any text, so only that read is guarded.
    /// </summary>
    internal sealed class ToolFallbackChatClient(IChatClient inner) : DelegatingChatClient(inner)
    {
        public override async Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            try
            {
                return await base.GetResponseAsync(messages, options, cancellationToken);
            }
            catch (ClientResultException exception) when (IsRefusedWithTools(exception, options))
            {
                return await base.GetResponseAsync(messages, WithoutTools(options), cancellationToken);
            }
        }

        public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await using IAsyncEnumerator<ChatResponseUpdate> updates =
                base.GetStreamingResponseAsync(messages, options, cancellationToken).GetAsyncEnumerator(cancellationToken);

            bool retry = false;
            bool started = false;
            try
            {
                started = await updates.MoveNextAsync();
            }
            catch (ClientResultException exception) when (IsRefusedWithTools(exception, options))
            {
                retry = true;
            }

            if (retry)
            {
                await foreach (ChatResponseUpdate update in base.GetStreamingResponseAsync(messages, WithoutTools(options), cancellationToken))
                {
                    yield return update;
                }

                yield break;
            }

            while (started)
            {
                yield return updates.Current;
                started = await updates.MoveNextAsync();
            }
        }

        private static bool IsRefusedWithTools(ClientResultException exception, ChatOptions? options) =>
            exception.Status is 400 or 500 && options?.Tools is { Count: > 0 };

        private static ChatOptions? WithoutTools(ChatOptions? options)
        {
            if (options is null)
            {
                return null;
            }

            ChatOptions withoutTools = options.Clone();
            withoutTools.Tools = null;
            withoutTools.ToolMode = null;
            return withoutTools;
        }
    }
}
