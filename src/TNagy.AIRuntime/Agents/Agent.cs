using System.ComponentModel;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;

namespace TNagy.AIRuntime.Agents;

/// <summary>
/// A chat client with a name, instructions and tools. The agent runs the tools the model calls, and can delegate a task to
/// its subagents, which are agents offered to the model as tools. An agent keeps no state between runs, so one instance can
/// serve several runs at once when its chat client and tools can.
/// </summary>
public sealed partial class Agent
{
    private readonly IChatClient _client;
    private readonly string? _instructions;
    private readonly ChatOptions? _chatOptions;
    private readonly AITool[] _tools;
    private readonly Agent[] _subagents;
    private readonly int _maxIterations;
    private readonly bool _concurrent;

    /// <param name="name">
    /// Letters, digits, '_' and '-', at most 64. A parent agent offers this agent to its model as a tool with this name.
    /// </param>
    /// <param name="client">The model the agent uses. The agent does not dispose it.</param>
    /// <param name="options">Instructions, tools, subagents and limits. They are copied, so later changes have no effect.</param>
    public Agent(string name, IChatClient client, AgentOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(client);
        if (!ValidName().IsMatch(name))
        {
            throw new ArgumentException($"'{name}' is not a valid agent name: use letters, digits, '_' and '-', at most 64.", nameof(name));
        }

        options ??= new AgentOptions();
        ArgumentOutOfRangeException.ThrowIfLessThan(options.MaxIterations, 1, nameof(options));

        Name = name;
        Description = options.Description ?? $"Delegates a task to the agent {name}.";
        _client = client;
        _instructions = options.Instructions;
        _chatOptions = options.ChatOptions?.Clone();
        _tools = [.. _chatOptions?.Tools ?? [], .. options.Tools];
        _subagents = [.. options.Subagents];
        _maxIterations = options.MaxIterations;
        _concurrent = options.AllowConcurrentToolCalls;

        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var toolName in _tools.Select(tool => tool.Name).Concat(_subagents.Select(agent => agent.Name)))
        {
            if (!names.Add(toolName))
            {
                throw new ArgumentException($"Two tools or subagents of {name} are called '{toolName}'.", nameof(options));
            }
        }
    }

    /// <summary>The agent's name, and the tool name a parent agent offers it under.</summary>
    public string Name { get; }

    /// <summary>What a parent agent's model is told about this agent, so it knows when to delegate to it.</summary>
    public string Description { get; }

    /// <summary>Runs the agent on one task.</summary>
    public Task<AgentResult> RunAsync(string task, AgentRunLimits? limits = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(task);
        return RunAsync([new ChatMessage(ChatRole.User, task)], limits, cancellationToken);
    }

    /// <summary>
    /// Runs the agent on a conversation. To continue it, add <see cref="ChatResponse.Messages"/> of the result and the next
    /// user message to the same list and call again. Do not put the instructions in the list: the agent adds them.
    /// </summary>
    public async Task<AgentResult> RunAsync(IEnumerable<ChatMessage> messages, AgentRunLimits? limits = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(messages);
        var run = new Run(limits ?? new AgentRunLimits());
        var response = await InvokeAsync([.. messages], run, depth: 0, cancellationToken).ConfigureAwait(false);
        return new AgentResult(response, run.Calls);
    }

    private async Task<ChatResponse> InvokeAsync(List<ChatMessage> messages, Run run, int depth, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrEmpty(_instructions))
        {
            messages.Insert(0, new ChatMessage(ChatRole.System, _instructions));
        }

        var options = _chatOptions?.Clone() ?? new ChatOptions();
        List<AITool> tools = [.. _tools];
        if (depth < run.Limits.MaxDepth)
        {
            tools.AddRange(_subagents.Select(subagent => subagent.AsTool(run, depth + 1)));
        }

        options.Tools = tools.Count > 0 ? tools : null;

        // Not disposed: disposing it would dispose the caller's client.
        var invoker = new FunctionInvokingChatClient(_client)
        {
            MaximumIterationsPerRequest = _maxIterations,
            AllowConcurrentInvocation = _concurrent,
        };
        return await invoker.GetResponseAsync(messages, options, cancellationToken).ConfigureAwait(false);
    }

    private AIFunction AsTool(Run run, int depth) => AIFunctionFactory.Create(
        async ([Description("The task, with everything needed to do it. The agent sees nothing else.")] string task,
            CancellationToken cancellationToken) =>
        {
            if (!run.TryStartCall())
            {
                return $"Not run: the limit of {run.Limits.MaxSubagentCalls} subagent calls is used up. Answer with what you have.";
            }

            try
            {
                var response = await InvokeAsync([new ChatMessage(ChatRole.User, task)], run, depth, cancellationToken).ConfigureAwait(false);
                run.Add(new SubagentCall(Name, depth, task, response.Text, response.Usage));
                return response.Text;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                run.Add(new SubagentCall(Name, depth, task, null, null, exception));
                throw;
            }
        },
        new AIFunctionFactoryOptions { Name = Name, Description = Description });

    [GeneratedRegex(@"^[A-Za-z0-9_-]{1,64}\z")]
    private static partial Regex ValidName();

    /// <summary>What the agents of one run share.</summary>
    private sealed class Run(AgentRunLimits limits)
    {
        private readonly Lock _gate = new();
        private readonly List<SubagentCall> _calls = [];
        private int _started;

        public AgentRunLimits Limits { get; } = limits;

        public IReadOnlyList<SubagentCall> Calls
        {
            get
            {
                lock (_gate)
                {
                    return [.. _calls];
                }
            }
        }

        public bool TryStartCall()
        {
            lock (_gate)
            {
                if (_started >= Limits.MaxSubagentCalls)
                {
                    return false;
                }

                _started++;
                return true;
            }
        }

        public void Add(SubagentCall call)
        {
            lock (_gate)
            {
                _calls.Add(call);
            }
        }
    }
}
