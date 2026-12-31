using Microsoft.Extensions.AI;
using Moq;

using TNagy.AIRuntime.Agents;
using TNagy.AIRuntime.Skills;

namespace TNagy.AIRuntime.Tests;

[TestClass]
public sealed class AgentTests
{
    [TestMethod]
    public async Task RunAsync_SendsInstructionsAndReturnsTheReply()
    {
        var client = new ScriptedClient((_, _) => Say("hello"));
        var agent = new Agent("a", client, new AgentOptions { Instructions = "Be brief." });

        var result = await agent.RunAsync("Hi");

        Assert.AreEqual("hello", result.Text);
        Assert.IsEmpty(result.SubagentCalls);
        Assert.AreEqual("Be brief.", client.Requests[0].Messages[0].Text);
        Assert.IsNull(client.Requests[0].Options?.Tools);
    }

    [TestMethod]
    public async Task RunAsync_DelegatesToASubagentAndReturnsItsReplyToTheParent()
    {
        var childClient = new ScriptedClient((_, _) => Say("42"));
        var child = new Agent("math", childClient, new AgentOptions { Instructions = "Calculate." });
        var parentClient = new ScriptedClient(CallThenReport("math"));
        var parent = new Agent("lead", parentClient, new AgentOptions { Instructions = "Lead.", Subagents = [child] });

        var result = await parent.RunAsync("What is 6 x 7?");

        Assert.AreEqual("got 42", result.Text);
        var call = result.SubagentCalls.Single();
        Assert.AreEqual(("math", 1, "do it", "42"), (call.Agent, call.Depth, call.Task, call.Reply));
        CollectionAssert.AreEqual(new[] { "Calculate.", "do it" }, childClient.Requests[0].Messages.Select(m => m.Text).ToArray());
    }

    [TestMethod]
    public async Task RunAsync_RunsTheAgentsOwnTools()
    {
        var client = new ScriptedClient(CallThenReport("shout", "word"));
        var shout = AIFunctionFactory.Create((string word) => word.ToUpperInvariant(), "shout");
        var agent = new Agent("a", client, new AgentOptions { Tools = [shout] });

        var result = await agent.RunAsync("Shout.");

        Assert.AreEqual("got DO IT", result.Text);
    }

    [TestMethod]
    [DataRow(0, 0)]
    [DataRow(1, 1)]
    [DataRow(2, 2)]
    public async Task RunAsync_OffersSubagentsOnlyDownToTheDepthLimit(int maxDepth, int expectedCalls)
    {
        var leaf = new Agent("leaf", new ScriptedClient((_, _) => Say("leaf")));
        var middle = new Agent("middle", new ScriptedClient(CallIfOffered("leaf")), new AgentOptions { Subagents = [leaf] });
        var top = new Agent("top", new ScriptedClient(CallIfOffered("middle")), new AgentOptions { Subagents = [middle] });

        var result = await top.RunAsync("go", new AgentRunLimits { MaxDepth = maxDepth });

        Assert.HasCount(expectedCalls, result.SubagentCalls);
    }

    [TestMethod]
    public async Task RunAsync_RefusesCallsBeyondTheLimit()
    {
        var childClient = new ScriptedClient((_, _) => Say("done"));
        var child = new Agent("child", childClient);
        var parentClient = new ScriptedClient((messages, _) => Results(messages).Count switch
        {
            0 => Call(("child", "task"), ("child", "task")),
            _ => Say(string.Join('|', Results(messages))),
        });
        var parent = new Agent("lead", parentClient, new AgentOptions { Subagents = [child] });

        var result = await parent.RunAsync("go", new AgentRunLimits { MaxSubagentCalls = 1 });

        Assert.HasCount(1, childClient.Requests);
        Assert.HasCount(1, result.SubagentCalls);
        Assert.Contains("Not run", result.Text);
    }

    [TestMethod]
    public async Task RunAsync_RecordsAFailingSubagentAndGoesOn()
    {
        var child = new Agent("child", new ScriptedClient((_, _) => throw new HttpRequestException("down")));
        var parent = new Agent("lead", new ScriptedClient(CallThenReport("child")), new AgentOptions { Subagents = [child] });

        var result = await parent.RunAsync("go");

        Assert.StartsWith("got ", result.Text);
        Assert.IsInstanceOfType<HttpRequestException>(result.SubagentCalls.Single().Error);
    }

    [TestMethod]
    public async Task RunAsync_StopsAModelThatKeepsCallingTools()
    {
        var client = new ScriptedClient((_, _) => Call(("noop", "x")));
        var noop = AIFunctionFactory.Create((string task) => "ok", "noop");
        var agent = new Agent("a", client, new AgentOptions { Tools = [noop], MaxIterations = 2 });

        await agent.RunAsync("go");

        Assert.IsLessThanOrEqualTo(3, client.Requests.Count);
    }

    [TestMethod]
    public void Constructor_RejectsBadAndDuplicateNames()
    {
        var client = new ScriptedClient((_, _) => Say(""));
        var child = new Agent("child", client);

        Assert.ThrowsExactly<ArgumentException>(() => new Agent("has space", client));
        Assert.ThrowsExactly<ArgumentException>(() => new Agent("line\n", client));
        Assert.ThrowsExactly<ArgumentException>(() => new Agent("lead", client, new AgentOptions { Subagents = [child, child] }));
    }

    [TestMethod]
    public async Task CreateAgent_SetsUpTheClientAndMovesToolsAndSkillsToTheAgent()
    {
        var client = new ScriptedClient((_, _) => Say("ok"));
        ChatClientOptions? used = null;
        var provider = new Mock<ILocalModelProvider>();
        provider.Setup(p => p.CreateChatClient("m", It.IsAny<ChatClientOptions>()))
            .Callback((string _, ChatClientOptions? o) => used = o)
            .Returns(client);
        var tool = AIFunctionFactory.Create(() => "ok", "from_client");
        var skills = AgentSkills.FromSkills([new AgentSkill("pdf-forms", "Fills forms.", "Do it.", "")]);

        var agent = provider.Object.CreateAgent("a", "m", new AgentOptions { Instructions = "Be brief." },
            new ChatClientOptions { Tools = [tool], Skills = skills, RunToolCalls = true, ReasoningEffort = ReasoningEffort.None });
        await agent.RunAsync("Hi");

        Assert.IsNotNull(used);
        Assert.AreEqual(false, used.RetryWithoutToolsOnServerError);
        Assert.AreEqual(ReasoningEffort.None, used.ReasoningEffort);
        Assert.IsNull(used.RunToolCalls);
        Assert.IsNull(used.Tools);
        Assert.IsNull(used.Skills);
        var request = client.Requests.Single();
        Assert.StartsWith("Be brief.", request.Messages[0].Text);
        Assert.Contains("pdf-forms", request.Messages[0].Text);
        CollectionAssert.AreEquivalent(new[] { "from_client", "load_skill", "read_skill_file" }, request.Options!.Tools!.Select(t => t.Name).ToArray());
    }

    private static ChatResponse Say(string text) => new(new ChatMessage(ChatRole.Assistant, text));

    private static ChatResponse Call(params (string Name, string Value)[] calls) => new(new ChatMessage(ChatRole.Assistant,
        [.. calls.Select(c => (AIContent)new FunctionCallContent(Guid.NewGuid().ToString("N"), c.Name,
            new Dictionary<string, object?> { ["task"] = c.Value, ["word"] = c.Value }))]));

    private static List<string> Results(IReadOnlyList<ChatMessage> messages) =>
        [.. messages.SelectMany(m => m.Contents).OfType<FunctionResultContent>().Select(r => r.Result?.ToString() ?? "")];

    private static Func<IReadOnlyList<ChatMessage>, ChatOptions?, ChatResponse> CallThenReport(string name, string argument = "task") =>
        (messages, _) => Results(messages) is [var first, ..] ? Say($"got {first}") : Call((name, "do it"));

    private static Func<IReadOnlyList<ChatMessage>, ChatOptions?, ChatResponse> CallIfOffered(string name) =>
        (messages, options) => Results(messages).Count == 0 && options?.Tools?.Any(t => t.Name == name) == true
            ? Call((name, "go"))
            : Say("done");

    private sealed class ScriptedClient(Func<IReadOnlyList<ChatMessage>, ChatOptions?, ChatResponse> reply) : IChatClient
    {
        public List<(List<ChatMessage> Messages, ChatOptions? Options)> Requests { get; } = [];

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            var sent = messages.ToList();
            Requests.Add((sent, options));
            return Task.FromResult(reply(sent, options));
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }
}
