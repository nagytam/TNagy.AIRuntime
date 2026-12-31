using Microsoft.Extensions.AI;

namespace TNagy.AIRuntime.Agents;

/// <summary>Creates agents on a provider's models.</summary>
public static class LocalAgents
{
    /// <summary>
    /// Creates an agent that uses one of the provider's models, with a chat client set up for agents. The agent runs the tool
    /// calls itself, so <see cref="ChatClientOptions.RunToolCalls"/> is ignored, and the tools and skills of
    /// <paramref name="chatOptions"/> become the agent's. The fallback without tools is off unless the options turn it on,
    /// because it would make the agent answer without ever using its tools or subagents.
    /// </summary>
    /// <param name="provider">The provider that serves the model.</param>
    /// <param name="name">The agent's name: letters, digits, '_' and '-', at most 64.</param>
    /// <param name="model">The model the agent uses.</param>
    /// <param name="options">Instructions, tools, subagents and limits.</param>
    /// <param name="chatOptions">Options for the chat client, such as the reasoning effort.</param>
    public static Agent CreateAgent(
        this ILocalModelProvider provider,
        string name,
        string model,
        AgentOptions? options = null,
        ChatClientOptions? chatOptions = null)
    {
        ArgumentNullException.ThrowIfNull(provider);
        options ??= new AgentOptions();

        var client = provider.CreateChatClient(model, new ChatClientOptions
        {
            ReasoningEffort = chatOptions?.ReasoningEffort,
            MaxRetries = chatOptions?.MaxRetries,
            RetryWithoutToolsOnServerError = chatOptions?.RetryWithoutToolsOnServerError ?? false,
        });

        var skills = chatOptions?.Skills is { Skills.Count: > 0 } configured ? configured : null;
        return new Agent(name, client, options with
        {
            Tools = [.. options.Tools, .. chatOptions?.Tools ?? [], .. skills?.Tools ?? []],
            Instructions = skills is null
                ? options.Instructions
                : string.Join("\n\n", new[] { options.Instructions, skills.Instructions }.Where(text => !string.IsNullOrEmpty(text))),
        });
    }
}
