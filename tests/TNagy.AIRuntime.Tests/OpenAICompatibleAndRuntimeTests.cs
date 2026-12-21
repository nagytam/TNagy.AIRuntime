using System.Net.Http.Headers;
using Microsoft.Extensions.AI;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using TNagy.AIRuntime.Internal;
using TNagy.AIRuntime.OpenAICompatible;

namespace TNagy.AIRuntime.Tests;

[TestClass]
public class OpenAICompatibleOptionsTests
{
    [TestMethod]
    public void Constructor_stores_values_and_default_probe_timeout()
    {
        var options = new OpenAICompatibleOptions("lmstudio", "LM Studio", new Uri("http://localhost:1234/v1"), "key");

        Assert.AreEqual("lmstudio", options.Id);
        Assert.AreEqual("LM Studio", options.DisplayName);
        Assert.AreEqual("http://localhost:1234/v1", options.Endpoint.ToString());
        Assert.AreEqual("key", options.ApiKey);
        Assert.AreEqual(TimeSpan.FromSeconds(3), options.ProbeTimeout);
    }

    [TestMethod]
    public void Constructor_rejects_blank_id()
    {
        Assert.ThrowsException<ArgumentException>(() => new OpenAICompatibleOptions(" ", "X", new Uri("http://localhost/v1")));
    }

    [TestMethod]
    public void Constructor_rejects_blank_display_name()
    {
        Assert.ThrowsException<ArgumentException>(() => new OpenAICompatibleOptions("x", "", new Uri("http://localhost/v1")));
    }

    [TestMethod]
    public void Constructor_rejects_null_endpoint()
    {
        Assert.ThrowsException<ArgumentNullException>(() => new OpenAICompatibleOptions("x", "X", null!));
    }
}

[TestClass]
public class OpenAICompatibleClientsTests
{
    [TestMethod]
    [DataRow("http://localhost:1234/v1", "http://localhost:1234/v1/")]
    [DataRow("http://localhost:1234/v1/", "http://localhost:1234/v1/")]
    public void NormalizeBase_adds_single_trailing_slash(string input, string expected)
    {
        Assert.AreEqual(expected, OpenAICompatibleClients.NormalizeBase(new Uri(input)).ToString());
    }

    [TestMethod]
    public void CreateChatClient_returns_client_with_blank_key_allowed()
    {
        var chat = OpenAICompatibleClients.CreateChatClient(new Uri("http://localhost:1234/v1"), apiKey: null, "qwen");

        Assert.IsNotNull(chat);
    }

    [TestMethod]
    public void CreateEmbeddingGenerator_returns_generator_with_key()
    {
        var generator = OpenAICompatibleClients.CreateEmbeddingGenerator(new Uri("http://localhost:1234/v1"), "k", "embed");

        Assert.IsNotNull(generator);
    }
}

[TestClass]
public class OpenAICompatibleProviderTests
{
    private static OpenAICompatibleProvider Provider(FakeHandler handler, string? apiKey = null) =>
        new(new OpenAICompatibleOptions("lmstudio", "LM Studio", new Uri("http://localhost:1234/v1"), apiKey), new HttpClient(handler));

    [TestMethod]
    public async Task ListModels_reads_ids_and_sends_bearer_key()
    {
        var handler = new FakeHandler(r =>
        {
            Assert.AreEqual("Bearer secret", r.Headers.Authorization?.ToString());
            return FakeHandler.Json("""{"object":"list","data":[{"id":"qwen2.5-7b"},{"id":"phi-4"}]}""");
        });
        using var provider = Provider(handler, apiKey: "secret");

        var models = await provider.ListModelsAsync();

        CollectionAssert.AreEqual(new[] { "qwen2.5-7b", "phi-4" }, models.Select(m => m.Name).ToArray());
        CollectionAssert.AreEqual(new[] { "GET /v1/models" }, handler.Requests.ToArray());
    }

    [TestMethod]
    public async Task ListModels_sends_no_authorization_header_without_key()
    {
        var handler = new FakeHandler(r =>
        {
            Assert.IsNull(r.Headers.Authorization);
            return FakeHandler.Json("""{"data":[]}""");
        });
        using var provider = Provider(handler);

        var models = await provider.ListModelsAsync();

        Assert.AreEqual(0, models.Count);
    }

    [TestMethod]
    public async Task ListModels_ignores_entries_without_string_id()
    {
        using var provider = Provider(new FakeHandler(_ => FakeHandler.Json("""{"data":[{"id":5},{"name":"x"},{"id":"ok"}]}""")));

        var models = await provider.ListModelsAsync();

        CollectionAssert.AreEqual(new[] { "ok" }, models.Select(m => m.Name).ToArray());
    }

    [TestMethod]
    public async Task ListModels_returns_empty_when_data_is_missing()
    {
        using var provider = Provider(new FakeHandler(_ => FakeHandler.Json("{}")));

        Assert.AreEqual(0, (await provider.ListModelsAsync()).Count);
    }

    [TestMethod]
    public async Task ListModels_throws_provider_unavailable_on_http_error()
    {
        using var provider = Provider(new FakeHandler(_ => FakeHandler.NotFound()));

        var ex = await Assert.ThrowsAsync<ProviderUnavailableException>(() => provider.ListModelsAsync());

        StringAssert.Contains(ex.Message, "404");
    }

    [TestMethod]
    public async Task ListModels_throws_provider_unavailable_on_malformed_json()
    {
        using var provider = Provider(new FakeHandler(_ => FakeHandler.Json("not json")));

        await Assert.ThrowsAsync<ProviderUnavailableException>(() => provider.ListModelsAsync());
    }

    [TestMethod]
    public async Task Status_is_running_when_endpoint_answers()
    {
        using var provider = Provider(new FakeHandler(_ => FakeHandler.Json("""{"data":[]}""")));

        var status = await provider.GetStatusAsync();

        Assert.IsTrue(status.IsRunning);
        Assert.IsTrue(status.IsInstalled);
        Assert.IsNull(status.ExecutablePath);
        Assert.AreEqual("http://localhost:1234/v1", status.Endpoint.ToString());
    }

    [TestMethod]
    public async Task Status_is_not_running_when_endpoint_is_down()
    {
        using var provider = Provider(FakeHandler.Down());

        var status = await provider.GetStatusAsync();

        Assert.IsFalse(status.IsRunning);
    }

    [TestMethod]
    public async Task Status_is_not_running_when_server_returns_malformed_json()
    {
        using var provider = Provider(new FakeHandler(_ => FakeHandler.Json("<html>")));

        var status = await provider.GetStatusAsync();

        Assert.IsFalse(status.IsRunning);
    }

    [TestMethod]
    public async Task Install_succeeds_when_endpoint_is_reachable()
    {
        using var provider = Provider(new FakeHandler(_ => FakeHandler.Json("""{"data":[]}""")));

        var result = await provider.InstallAsync();

        Assert.IsTrue(result.Succeeded);
        Assert.IsNull(result.Method);
    }

    [TestMethod]
    public async Task Install_explains_when_endpoint_is_down()
    {
        using var provider = Provider(FakeHandler.Down());

        var result = await provider.InstallAsync();

        Assert.IsFalse(result.Succeeded);
        StringAssert.Contains(result.Message, "Start it yourself");
    }

    [TestMethod]
    public async Task Start_succeeds_when_reachable_and_throws_when_not()
    {
        using var up = Provider(new FakeHandler(_ => FakeHandler.Json("""{"data":[]}""")));
        await up.StartAsync();

        using var down = Provider(FakeHandler.Down());
        await Assert.ThrowsAsync<ProviderUnavailableException>(() => down.StartAsync());
    }

    [TestMethod]
    public async Task Pull_is_not_supported()
    {
        using var provider = Provider(FakeHandler.Down());

        var ex = await Assert.ThrowsAsync<LocalAIException>(async () =>
        {
            await foreach (var _ in provider.PullModelAsync("m")) { }
        });

        StringAssert.Contains(ex.Message, "downloading models");
    }

    [TestMethod]
    public async Task Delete_is_not_supported()
    {
        using var provider = Provider(FakeHandler.Down());

        await Assert.ThrowsAsync<LocalAIException>(() => provider.DeleteModelAsync("m"));
    }

    [TestMethod]
    public void Clients_are_created_for_models()
    {
        using var provider = Provider(FakeHandler.Down());

        Assert.IsNotNull(provider.CreateChatClient("qwen"));
        Assert.IsNotNull(provider.CreateEmbeddingGenerator("embed"));
    }

    [TestMethod]
    public void Clients_reject_blank_model_names()
    {
        using var provider = Provider(FakeHandler.Down());

        Assert.ThrowsException<ArgumentException>(() => provider.CreateChatClient(""));
        Assert.ThrowsException<ArgumentException>(() => provider.CreateEmbeddingGenerator(" "));
    }

    [TestMethod]
    public void Id_and_DisplayName_come_from_options()
    {
        using var provider = Provider(FakeHandler.Down());

        Assert.AreEqual("lmstudio", provider.Id);
        Assert.AreEqual("LM Studio", provider.DisplayName);
    }
}

[TestClass]
public class ProviderContractTests
{
    [TestMethod]
    public void Mocked_provider_is_usable_through_interface()
    {
        var provider = new Mock<ILocalModelProvider>();
        provider.SetupGet(p => p.Id).Returns("mock");
        provider.Setup(p => p.CreateChatClient("m")).Returns(new Mock<IChatClient>().Object);

        var chat = provider.Object.CreateChatClient("m");

        Assert.IsNotNull(chat);
        provider.Verify(p => p.CreateChatClient("m"), Times.Once);
    }
}

[TestClass]
public class LocalAIRuntimeTests
{
    private static Mock<ILocalModelProvider> Provider(string id = "p", bool installed = true, bool installSucceeds = true)
    {
        var provider = new Mock<ILocalModelProvider>();
        provider.SetupGet(p => p.Id).Returns(id);
        provider.SetupGet(p => p.DisplayName).Returns(id.ToUpperInvariant());
        provider.Setup(p => p.GetStatusAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProviderStatus(id, installed, installed ? "/bin/x" : null, false, null, new Uri("http://localhost")));
        provider.Setup(p => p.InstallAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new InstallResult(installSucceeds, "m", installSucceeds ? "ok" : "nope", null));
        provider.Setup(p => p.StartAsync(It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        return provider;
    }

    [TestMethod]
    public void Constructor_rejects_duplicate_ids_case_insensitively()
    {
        Assert.ThrowsException<ArgumentException>(() =>
            new LocalAIRuntime([Provider("Same").Object, Provider("same").Object]));
    }

    [TestMethod]
    public void Constructor_rejects_null_provider_list()
    {
        Assert.ThrowsException<ArgumentNullException>(() => new LocalAIRuntime(null!));
    }

    [TestMethod]
    public void GetProvider_is_case_insensitive_and_throws_for_unknown()
    {
        var runtime = new LocalAIRuntime([Provider("ollama").Object]);

        Assert.AreEqual("ollama", runtime.GetProvider("OLLAMA").Id);
        Assert.ThrowsException<LocalAIException>(() => runtime.GetProvider("nope"));
    }

    [TestMethod]
    public void Providers_lists_all_registered()
    {
        var runtime = new LocalAIRuntime([Provider("a").Object, Provider("b").Object]);

        CollectionAssert.AreEqual(new[] { "a", "b" }, runtime.Providers.Select(p => p.Id).ToArray());
    }

    [TestMethod]
    public async Task EnsureReady_starts_installed_provider_without_installing()
    {
        var provider = Provider(installed: true);
        var runtime = new LocalAIRuntime([provider.Object]);

        var ready = await runtime.EnsureReadyAsync("p");

        Assert.AreSame(provider.Object, ready);
        provider.Verify(p => p.InstallAsync(It.IsAny<CancellationToken>()), Times.Never);
        provider.Verify(p => p.StartAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [TestMethod]
    public async Task EnsureReady_installs_then_starts_missing_provider()
    {
        var provider = Provider(installed: false);
        var runtime = new LocalAIRuntime([provider.Object]);

        await runtime.EnsureReadyAsync("p");

        provider.Verify(p => p.InstallAsync(It.IsAny<CancellationToken>()), Times.Once);
        provider.Verify(p => p.StartAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [TestMethod]
    public async Task EnsureReady_throws_when_install_is_disallowed()
    {
        var provider = Provider(installed: false);
        var runtime = new LocalAIRuntime([provider.Object]);

        var ex = await Assert.ThrowsAsync<ProviderNotInstalledException>(() => runtime.EnsureReadyAsync("p", installIfMissing: false));

        StringAssert.Contains(ex.Message, "not installed");
        provider.Verify(p => p.InstallAsync(It.IsAny<CancellationToken>()), Times.Never);
        provider.Verify(p => p.StartAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [TestMethod]
    public async Task EnsureReady_throws_with_install_message_when_install_fails()
    {
        var provider = Provider(installed: false, installSucceeds: false);
        var runtime = new LocalAIRuntime([provider.Object]);

        var ex = await Assert.ThrowsAsync<ProviderNotInstalledException>(() => runtime.EnsureReadyAsync("p"));

        StringAssert.Contains(ex.Message, "installation failed");
        StringAssert.Contains(ex.Message, "nope");
        provider.Verify(p => p.StartAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [TestMethod]
    public async Task EnsureReady_propagates_start_failure()
    {
        var provider = Provider(installed: true);
        provider.Setup(p => p.StartAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ProviderUnavailableException("down"));
        var runtime = new LocalAIRuntime([provider.Object]);

        await Assert.ThrowsAsync<ProviderUnavailableException>(() => runtime.EnsureReadyAsync("p"));
    }

    [TestMethod]
    public async Task EnsureReady_for_unknown_provider_throws()
    {
        var runtime = new LocalAIRuntime([]);

        await Assert.ThrowsAsync<LocalAIException>(() => runtime.EnsureReadyAsync("missing"));
    }

    [TestMethod]
    public void Builder_registers_ollama_and_openai_compatible_providers()
    {
        var runtime = LocalAIRuntime.CreateBuilder()
            .AddOllama(o => o.AutoStartServer = false)
            .AddOpenAICompatible("lmstudio", "LM Studio", new Uri("http://localhost:1234/v1"))
            .Build();

        CollectionAssert.AreEqual(new[] { "ollama", "lmstudio" }, runtime.Providers.Select(p => p.Id).ToArray());
        Assert.AreEqual("LM Studio", runtime.GetProvider("LMSTUDIO").DisplayName);
    }

    [TestMethod]
    public void Builder_accepts_custom_platform()
    {
        var custom = Provider("native-mac");

        var runtime = LocalAIRuntime.CreateBuilder().AddProvider(custom.Object).Build();

        Assert.AreSame(custom.Object, runtime.GetProvider("native-mac"));
    }

    [TestMethod]
    public void Builder_rejects_null_provider()
    {
        Assert.ThrowsException<ArgumentNullException>(() => LocalAIRuntime.CreateBuilder().AddProvider(null!));
    }

    [TestMethod]
    public void Builder_rejects_duplicate_ids()
    {
        Assert.ThrowsException<ArgumentException>(() => LocalAIRuntime.CreateBuilder()
            .AddOllama()
            .AddOllama()
            .Build());
    }

    [TestMethod]
    public void Builder_with_no_providers_builds_empty_runtime()
    {
        var runtime = LocalAIRuntime.CreateBuilder().Build();

        Assert.AreEqual(0, runtime.Providers.Count);
    }
}

[TestClass]
public class ModelRecordTests
{
    [TestMethod]
    public void PullProgress_fraction_is_null_when_size_unknown()
    {
        Assert.IsNull(new PullProgress("downloading", null, 10).Fraction);
        Assert.IsNull(new PullProgress("downloading", 0, 10).Fraction);
        Assert.IsNull(new PullProgress("downloading", 100, null).Fraction);
    }

    [TestMethod]
    public void PullProgress_fraction_is_completed_over_total()
    {
        Assert.AreEqual(0.25, new PullProgress("downloading", 200, 50).Fraction);
    }

    [TestMethod]
    [DataRow("success", true)]
    [DataRow("SUCCESS", true)]
    [DataRow("downloading", false)]
    public void PullProgress_IsComplete_matches_success_status(string status, bool expected)
    {
        Assert.AreEqual(expected, new PullProgress(status, null, null).IsComplete);
    }

    [TestMethod]
    public void Exceptions_form_a_hierarchy()
    {
        Assert.IsTrue(typeof(LocalAIException).IsAssignableFrom(typeof(ProviderNotInstalledException)));
        Assert.IsTrue(typeof(LocalAIException).IsAssignableFrom(typeof(ProviderUnavailableException)));
    }
}
