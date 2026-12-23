using Microsoft.Extensions.AI;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TNagy.AIRuntime.MlxLm;

namespace TNagy.AIRuntime.Tests;

/// <summary>An inner chat client that returns fixed text, or streams fixed chunks.</summary>
internal sealed class FixedChatClient(string text, params string[] chunks) : IChatClient
{
    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, text)));

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        foreach (var chunk in chunks)
        {
            yield return new ChatResponseUpdate(ChatRole.Assistant, chunk);
            await Task.Yield();
        }
    }

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose()
    {
    }
}

/// <summary>Records the program and arguments it was asked to run, and answers with a fixed result.</summary>
internal sealed class RecordingProcessRunner(ProcessResult result) : IProcessRunner
{
    public List<string> Calls { get; } = [];

    public Task<ProcessResult> RunAsync(string fileName, IReadOnlyList<string> arguments, CancellationToken cancellationToken = default)
    {
        Calls.Add(fileName + " " + string.Join(' ', arguments));
        return Task.FromResult(result);
    }
}

[TestClass]
public class MlxLmOutputTests
{
    [TestMethod]
    public async Task Responses_drop_chat_control_tokens()
    {
        var client = new SpecialTokenChatClient(new FixedChatClient("Pong!<|im_end|>"));

        var response = await client.GetResponseAsync("ping");

        Assert.AreEqual("Pong!", response.Text);
    }

    [TestMethod]
    public async Task Streams_drop_a_control_token_split_across_chunks()
    {
        var client = new SpecialTokenChatClient(new FixedChatClient("", "Pong!<|i", "m_en", "d|>"));

        var text = await CollectStreamAsync(client);

        Assert.AreEqual("Pong!", text);
    }

    [TestMethod]
    public async Task Streams_keep_a_lone_angle_bracket()
    {
        var client = new SpecialTokenChatClient(new FixedChatClient("", "1 <", " 2 > 1"));

        var text = await CollectStreamAsync(client);

        Assert.AreEqual("1 < 2 > 1", text);
    }

    [TestMethod]
    public async Task Streams_flush_a_held_prefix_that_never_completes()
    {
        var client = new SpecialTokenChatClient(new FixedChatClient("", "tail <|im"));

        var text = await CollectStreamAsync(client);

        Assert.AreEqual("tail <|im", text);
    }

    [TestMethod]
    public async Task Status_reports_the_installed_mlx_lm_version()
    {
        using var venv = new TempDirectory();
        Directory.CreateDirectory(Path.Combine(venv.Path, "bin"));
        File.WriteAllText(Path.Combine(venv.Path, "bin", "python3"), "");
        using var exe = new TempDirectory();
        var server = Path.Combine(exe.Path, "mlx_lm.server");
        File.WriteAllText(server, "");
        var runner = new RecordingProcessRunner(new ProcessResult(0, "0.24.1\n", ""));
        var provider = new MlxLmProvider(
            new MlxLmOptions { VirtualEnvironmentDirectory = venv.Path, ExecutablePath = server },
            runner);

        var status = await provider.GetStatusAsync();
        await provider.GetStatusAsync();

        Assert.AreEqual("0.24.1", status.Version);
        Assert.AreEqual(1, runner.Calls.Count, "The version is read once and then remembered.");
    }

    [TestMethod]
    public async Task Status_has_no_version_when_mlx_lm_is_not_installed()
    {
        using var venv = new TempDirectory();
        var provider = new MlxLmProvider(new MlxLmOptions { VirtualEnvironmentDirectory = venv.Path });

        var status = await provider.GetStatusAsync();

        Assert.IsFalse(status.IsInstalled);
        Assert.IsNull(status.Version);
    }

    private static async Task<string> CollectStreamAsync(IChatClient client)
    {
        var text = new System.Text.StringBuilder();
        await foreach (var update in client.GetStreamingResponseAsync("ping"))
        {
            text.Append(update.Text);
        }

        return text.ToString();
    }
}
