using Microsoft.Extensions.AI;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using TNagy.AIRuntime.Internal;
using TNagy.AIRuntime.Mcp;

namespace TNagy.AIRuntime.Tests;

[TestClass]
public class McpServerOptionsTests
{
    [TestMethod]
    public void Stdio_stores_command_and_arguments()
    {
        var options = McpServerOptions.Stdio("files", "npx", "-y", "some-server");

        Assert.AreEqual("files", options.Name);
        Assert.AreEqual("npx", options.Command);
        CollectionAssert.AreEqual(new[] { "-y", "some-server" }, options.Arguments.ToArray());
        Assert.IsNull(options.Endpoint);
    }

    [TestMethod]
    public void Stdio_rejects_blank_command_and_blank_name()
    {
        Assert.ThrowsException<ArgumentException>(() => McpServerOptions.Stdio("files", " "));
        Assert.ThrowsException<ArgumentException>(() => McpServerOptions.Stdio(" ", "npx"));
    }

    [TestMethod]
    public void Http_accepts_absolute_http_and_https_only()
    {
        var options = McpServerOptions.Http("remote", new Uri("https://example.test/mcp"));

        Assert.AreEqual("https://example.test/mcp", options.Endpoint!.ToString());
        Assert.IsNull(options.Command);
        Assert.ThrowsException<ArgumentException>(() => McpServerOptions.Http("remote", new Uri("ftp://example.test/mcp")));
    }

    [TestMethod]
    public void Process_only_settings_are_rejected_for_http_servers()
    {
        var http = McpServerOptions.Http("remote", new Uri("http://localhost:3000/mcp"));
        Assert.ThrowsException<InvalidOperationException>(() => http.WithWorkingDirectory("/tmp"));

        var stdio = McpServerOptions.Stdio("files", "npx");
        Assert.ThrowsException<InvalidOperationException>(() => stdio.WithHeaders(new Dictionary<string, string> { ["x"] = "y" }));
    }
}

[TestClass]
public class ChatClientToolsTests
{
    private sealed class EchoTools
    {
        [System.ComponentModel.Description("Repeats the text back.")]
        public static string Echo([System.ComponentModel.Description("The text to repeat.")] string text) => "echo: " + text;
    }

    private static AIFunction EchoFunction() => AIFunctionFactory.Create(EchoTools.Echo, name: "echo");

    [TestMethod]
    public async Task Configured_tools_are_sent_with_every_request_without_running_them()
    {
        var inner = new Mock<IChatClient>();
        ChatOptions? seen = null;
        inner.Setup(c => c.GetResponseAsync(It.IsAny<IEnumerable<ChatMessage>>(), It.IsAny<ChatOptions?>(), It.IsAny<CancellationToken>()))
            .Callback<IEnumerable<ChatMessage>, ChatOptions?, CancellationToken>((_, o, _) => seen = o)
            .ReturnsAsync(new ChatResponse(new ChatMessage(ChatRole.Assistant, "hi")));

        IChatClient client = ChatClientPipeline.Decorate(
            inner.Object,
            new ChatClientOptions { Tools = [EchoFunction()] },
            fallbackByDefault: false);

        await client.GetResponseAsync("hello");

        Assert.IsNotNull(seen?.Tools);
        CollectionAssert.AreEqual(new[] { "echo" }, seen!.Tools!.Select(t => t.Name).ToArray());
    }

    [TestMethod]
    public async Task A_tool_already_on_the_request_is_not_added_twice()
    {
        var inner = new Mock<IChatClient>();
        ChatOptions? seen = null;
        inner.Setup(c => c.GetResponseAsync(It.IsAny<IEnumerable<ChatMessage>>(), It.IsAny<ChatOptions?>(), It.IsAny<CancellationToken>()))
            .Callback<IEnumerable<ChatMessage>, ChatOptions?, CancellationToken>((_, o, _) => seen = o)
            .ReturnsAsync(new ChatResponse(new ChatMessage(ChatRole.Assistant, "hi")));

        IChatClient client = ChatClientPipeline.Decorate(
            inner.Object,
            new ChatClientOptions { Tools = [EchoFunction()] },
            fallbackByDefault: false);

        await client.GetResponseAsync("hello", new ChatOptions { Tools = [EchoFunction()] });

        Assert.AreEqual(1, seen!.Tools!.Count);
    }

    [TestMethod]
    public async Task Without_RunToolCalls_a_tool_call_is_returned_to_the_application()
    {
        var inner = new Mock<IChatClient>();
        inner.Setup(c => c.GetResponseAsync(It.IsAny<IEnumerable<ChatMessage>>(), It.IsAny<ChatOptions?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ChatResponse(new ChatMessage(ChatRole.Assistant,
                [new FunctionCallContent("call-1", "echo", new Dictionary<string, object?> { ["text"] = "hi" })])));

        IChatClient client = ChatClientPipeline.Decorate(
            inner.Object,
            new ChatClientOptions { Tools = [EchoFunction()] },
            fallbackByDefault: false);

        ChatResponse response = await client.GetResponseAsync("hello");

        Assert.IsTrue(response.Messages.SelectMany(m => m.Contents).OfType<FunctionCallContent>().Any());
        inner.Verify(c => c.GetResponseAsync(It.IsAny<IEnumerable<ChatMessage>>(), It.IsAny<ChatOptions?>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [TestMethod]
    public async Task With_RunToolCalls_the_library_runs_the_tool_and_returns_the_final_answer()
    {
        var replies = new Queue<ChatResponse>(
        [
            new ChatResponse(new ChatMessage(ChatRole.Assistant,
                [new FunctionCallContent("call-1", "echo", new Dictionary<string, object?> { ["text"] = "hi" })])),
            new ChatResponse(new ChatMessage(ChatRole.Assistant, "done")),
        ]);

        var inner = new Mock<IChatClient>();
        inner.Setup(c => c.GetResponseAsync(It.IsAny<IEnumerable<ChatMessage>>(), It.IsAny<ChatOptions?>(), It.IsAny<CancellationToken>()))
            .Returns(() => Task.FromResult(replies.Dequeue()));

        IChatClient client = ChatClientPipeline.Decorate(
            inner.Object,
            new ChatClientOptions { Tools = [EchoFunction()], RunToolCalls = true },
            fallbackByDefault: false);

        ChatResponse response = await client.GetResponseAsync("hello");

        Assert.AreEqual("done", response.Text);
        inner.Verify(c => c.GetResponseAsync(It.IsAny<IEnumerable<ChatMessage>>(), It.IsAny<ChatOptions?>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [TestMethod]
    public async Task Without_tools_the_client_is_unchanged()
    {
        var inner = new Mock<IChatClient>();
        ChatOptions? seen = new();
        inner.Setup(c => c.GetResponseAsync(It.IsAny<IEnumerable<ChatMessage>>(), It.IsAny<ChatOptions?>(), It.IsAny<CancellationToken>()))
            .Callback<IEnumerable<ChatMessage>, ChatOptions?, CancellationToken>((_, o, _) => seen = o)
            .ReturnsAsync(new ChatResponse(new ChatMessage(ChatRole.Assistant, "hi")));

        IChatClient client = ChatClientPipeline.Decorate(inner.Object, new ChatClientOptions(), fallbackByDefault: false);

        await client.GetResponseAsync("hello");

        Assert.IsNull(seen);
    }
}
