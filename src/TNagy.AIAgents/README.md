# TNagy.AIAgents

Agents and subagents on top of [Microsoft.Extensions.AI](https://learn.microsoft.com/dotnet/ai/microsoft-extensions-ai).
An agent is an `IChatClient` with a name, instructions and tools. A subagent is an agent offered to another agent as a tool.
The package works with any `IChatClient` and does not depend on `TNagy.AIRuntime`.

```csharp
using Microsoft.Extensions.AI;
using TNagy.AIAgents;

var researcher = new Agent("researcher", smallModel, new AgentOptions
{
    Description = "Looks up facts about a topic.",
    Instructions = "Answer with short, factual notes.",
    Tools = [AIFunctionFactory.Create(SearchNotes, "search_notes", "Searches the notes.")],
});

var writer = new Agent("writer", largeModel, new AgentOptions
{
    Instructions = "Ask the researcher for facts before you write.",
    Subagents = [researcher],
});

var result = await writer.RunAsync("Write a paragraph about our release process.");
Console.WriteLine(result.Text);
foreach (var call in result.SubagentCalls)
    Console.WriteLine($"{call.Agent}: {call.Task} -> {call.Reply}");
```

## Behaviour

- A subagent starts with its own instructions and the task it was given. It does not see the parent's conversation.
- `AgentRunLimits` bounds one run: `MaxDepth` levels of delegation (2 by default) and `MaxSubagentCalls` calls in total (10).
  `AgentOptions.MaxIterations` bounds the rounds of tool calls of each agent.
- Calls run one after another unless `AllowConcurrentToolCalls` is set.
- A failing subagent or tool is reported to the model as an error, and the run goes on. Repeated failures end the run with
  the exception. `SubagentCall.Error` holds a subagent's exception.
- To continue a conversation, pass a list of messages to `RunAsync`, then add `result.Response.Messages` and the next
  message to it.

## With local models from TNagy.AIRuntime

```csharp
var client = ollama.CreateChatClient("qwen3.5:4b", new ChatClientOptions { RetryWithoutToolsOnServerError = false });
```

- **Turn the fallback without tools off.** It is on for Ollama by default: a refused request with tools is sent again without
  them, and the agent then answers without ever delegating. With it off, you get the error.
- **Leave `ChatClientOptions.RunToolCalls` off.** The agent runs the tool calls itself. A client that also runs them, because
  `RunToolCalls` or `Skills` is set, takes over the loop, and `MaxIterations` then no longer applies. The depth and call limits
  still do.
- **MCP tools** work as agent tools: pass `McpToolSet.Tools` to `AgentOptions.Tools`.
- **Choose a model that calls tools.** Some models ignore tools or write the call as plain text. `result.SubagentCalls` shows
  whether delegation happened.
- **Mind the context length.** Tool definitions count against it, and a server's default can be small.
