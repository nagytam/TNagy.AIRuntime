using Microsoft.Extensions.AI;

namespace TNagy.AIRuntime.Agents;

/// <summary>What an agent is told, what it can use and how far it goes.</summary>
public sealed record AgentOptions
{
    /// <summary>The system prompt.</summary>
    public string? Instructions { get; init; }

    /// <summary>What a parent agent's model is told about this agent. Set it on every subagent.</summary>
    public string? Description { get; init; }

    /// <summary>Tools the agent runs when its model calls them, for example made with <c>AIFunctionFactory.Create</c>.</summary>
    public IReadOnlyList<AITool> Tools { get; init; } = [];

    /// <summary>Agents this agent can delegate to.</summary>
    public IReadOnlyList<Agent> Subagents { get; init; } = [];

    /// <summary>Passed to the model with every request, such as the temperature.</summary>
    public ChatOptions? ChatOptions { get; init; }

    /// <summary>How many rounds of tool calls the agent runs in one invocation.</summary>
    public int MaxIterations { get; init; } = 10;

    /// <summary>
    /// Runs the tool and subagent calls of one reply at the same time. Off by default: subagents on different local models
    /// may not fit in memory together.
    /// </summary>
    public bool AllowConcurrentToolCalls { get; init; }
}

/// <summary>Limits for one run, shared by the agent and everything it delegates to.</summary>
public sealed record AgentRunLimits
{
    private readonly int _maxDepth = 2;
    private readonly int _maxSubagentCalls = 10;

    /// <summary>
    /// How many levels of delegation there are. 1 lets the agent use its subagents but not theirs; 0 turns delegation off.
    /// </summary>
    public int MaxDepth
    {
        get => _maxDepth;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _maxDepth = value;
        }
    }

    /// <summary>How many subagent calls the run may make in total. Further calls are answered with a refusal.</summary>
    public int MaxSubagentCalls
    {
        get => _maxSubagentCalls;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _maxSubagentCalls = value;
        }
    }
}

/// <summary>
/// One delegation: which agent, how deep, what it was asked and what it answered. <see cref="Reply"/> is null and
/// <see cref="Error"/> is set when it failed.
/// </summary>
public sealed record SubagentCall(string Agent, int Depth, string Task, string? Reply, UsageDetails? Usage, Exception? Error = null);

/// <summary>
/// The outcome of a run: the agent's own response, and the subagent calls in the order they finished. The response's usage
/// counts the agent's own requests; each call carries the usage of its subagent.
/// </summary>
public sealed record AgentResult(ChatResponse Response, IReadOnlyList<SubagentCall> SubagentCalls)
{
    /// <summary>The text of the agent's answer.</summary>
    public string Text => Response.Text;
}
