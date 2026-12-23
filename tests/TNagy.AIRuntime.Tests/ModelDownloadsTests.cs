using Microsoft.Extensions.AI;
using TNagy.AIRuntime;
using TNagy.AIRuntime.Ollama;

namespace TNagy.AIRuntime.Tests;

[TestClass]
public class ModelDownloadsTests
{
    [TestMethod]
    public void The_embedded_Ollama_library_is_sorted_distinct_and_not_empty()
    {
        var names = OllamaLibrary.Names;

        Assert.IsTrue(names.Count > 100);
        CollectionAssert.AreEqual(names.Distinct().ToList(), names.ToList());
        CollectionAssert.AreEqual(names.Order(StringComparer.Ordinal).ToList(), names.ToList());
        CollectionAssert.Contains(names.ToList(), "qwen3.5");
    }

    [TestMethod]
    public async Task PullAll_skips_installed_models_and_pulls_the_rest_in_order()
    {
        var provider = new FakeProvider(installed: ["qwen3.5:latest"]);

        var events = new List<ModelPullEvent>();
        await foreach (var step in provider.PullAllAsync(["qwen3.5", "llama3.2"]))
        {
            events.Add(step);
        }

        Assert.AreEqual(1, events.Count(e => e.Skipped));
        CollectionAssert.AreEqual(new[] { "llama3.2" }, provider.Pulled);
        Assert.IsTrue(events.Single(e => e.Model == "qwen3.5").Skipped);
    }

    [TestMethod]
    public async Task The_interface_pulls_one_list_or_all_models()
    {
        ILocalModelProvider provider = new FakeProvider(installed: []);

        // Individual model: PullModelAsync. List: PullModelsAsync with names. All: PullModelsAsync with no names.
        await foreach (var _ in provider.PullModelAsync("a")) { }
        await foreach (var _ in provider.PullModelsAsync(["b"])) { }
        await foreach (var _ in provider.PullModelsAsync()) { }

        CollectionAssert.AreEqual(new[] { "a", "b", "c" }, ((FakeProvider)provider).Pulled);
    }

    [TestMethod]
    public async Task PullAll_stops_at_the_first_error()
    {
        var provider = new FakeProvider(installed: [], failOn: "b");

        var action = async () =>
        {
            await foreach (var _ in provider.PullAllAsync(["a", "b", "c"])) { }
        };

        await Assert.ThrowsExceptionAsync<InsufficientDiskSpaceException>(action);
        CollectionAssert.AreEqual(new[] { "a" }, provider.Pulled);
    }

    [TestMethod]
    public async Task A_platform_without_a_library_says_so()
    {
        var provider = new FakeProvider(installed: [], hasLibrary: false);

        await Assert.ThrowsExceptionAsync<NotSupportedException>(() => provider.ListAvailableModelsAsync());
    }

    private sealed class FakeProvider(IEnumerable<string> installed, string? failOn = null, bool hasLibrary = true) : ILocalModelProvider
    {
        private readonly List<string> _installed = installed.ToList();
        public List<string> Pulled { get; } = [];

        public string Id => "fake";
        public string DisplayName => "Fake";

        public Task<ProviderStatus> GetStatusAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new ProviderStatus(Id, true, null, true, "1", new Uri("http://localhost/")));

        public Task<InstallResult> InstallAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new InstallResult(true, null, "ok", null));

        public Task StartAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<IReadOnlyList<LocalModelInfo>> ListModelsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<LocalModelInfo>>(_installed.Select(name =>
                new LocalModelInfo(name, 0, null, null, null, null, null)).ToList());

        public async IAsyncEnumerable<PullProgress> PullModelAsync(
            string model,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            if (model == failOn)
            {
                throw new InsufficientDiskSpaceException("disk full", 10, 1);
            }

            Pulled.Add(model);
            _installed.Add(model);
            yield return new PullProgress("success", 1, 1);
            await Task.CompletedTask;
        }

        public Task DeleteModelAsync(string model, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public IChatClient CreateChatClient(string model, ChatClientOptions? options = null) => throw new NotSupportedException();

        public IEmbeddingGenerator<string, Embedding<float>> CreateEmbeddingGenerator(string model) => throw new NotSupportedException();

        public Task<IReadOnlyList<string>> ListAvailableModelsAsync(CancellationToken cancellationToken = default) =>
            hasLibrary
                ? Task.FromResult<IReadOnlyList<string>>(["a", "b", "c"])
                : Task.FromException<IReadOnlyList<string>>(new NotSupportedException("no library"));
    }
}
