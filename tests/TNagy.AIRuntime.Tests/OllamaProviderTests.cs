using System.Net;
using Microsoft.Extensions.AI;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using TNagy.AIRuntime.Ollama;

namespace TNagy.AIRuntime.Tests;

[TestClass]
public class OllamaOptionsTests
{
    [TestMethod]
    public void Defaults_point_to_loopback_11434_and_auto_start()
    {
        var options = new OllamaOptions();

        Assert.AreEqual("http://127.0.0.1:11434/", options.Endpoint.ToString());
        Assert.IsTrue(options.AutoStartServer);
        Assert.IsFalse(options.StopServerOnDispose);
        Assert.AreEqual(TimeSpan.FromSeconds(30), options.StartupTimeout);
        Assert.AreEqual("Ollama.Ollama", options.PackageIds["winget"]);
        Assert.AreEqual("ollama", options.PackageIds["brew"]);
    }

    [TestMethod]
    public void PackageIds_lookup_is_case_insensitive()
    {
        var options = new OllamaOptions();

        Assert.IsTrue(options.PackageIds.ContainsKey("WinGet"));
    }
}

[TestClass]
public class OllamaProviderStatusTests
{
    private static OllamaProvider Provider(FakeHandler handler, Action<OllamaOptions>? configure = null)
    {
        var options = new OllamaOptions { AutoStartServer = false, ExecutablePath = "/tnagy/missing/ollama" };
        configure?.Invoke(options);
        return new OllamaProvider(options, httpClient: new HttpClient(handler));
    }

    [TestMethod]
    public void Id_and_DisplayName_are_ollama()
    {
        using var provider = Provider(FakeHandler.Down());

        Assert.AreEqual("ollama", provider.Id);
        Assert.AreEqual("Ollama", provider.DisplayName);
    }

    [TestMethod]
    public async Task GetStatus_reports_running_and_version_when_server_answers()
    {
        using var provider = Provider(FakeHandler.OllamaWith(_ => null));

        var status = await provider.GetStatusAsync();

        Assert.IsTrue(status.IsRunning);
        Assert.AreEqual("0.9.0", status.Version);
        Assert.IsTrue(status.IsInstalled, "A server that answers is installed, even without a program this library can find.");
        Assert.IsTrue(status.IsExternal, "This library did not start the server.");
        Assert.IsNull(status.ExecutablePath);
    }

    [TestMethod]
    public async Task GetStatus_reports_not_running_when_server_is_down()
    {
        using var provider = Provider(FakeHandler.Down());

        var status = await provider.GetStatusAsync();

        Assert.IsFalse(status.IsRunning);
        Assert.IsNull(status.Version);
    }

    [TestMethod]
    public async Task GetStatus_reports_not_running_when_version_endpoint_returns_error()
    {
        using var provider = Provider(new FakeHandler(_ => FakeHandler.NotFound()));

        var status = await provider.GetStatusAsync();

        Assert.IsFalse(status.IsRunning);
    }

    [TestMethod]
    public async Task GetStatus_reports_installed_when_explicit_executable_exists()
    {
        using var dir = new TempDirectory();
        var exe = dir.File("ollama");
        File.WriteAllText(exe, "x");
        using var provider = Provider(FakeHandler.Down(), o => o.ExecutablePath = exe);

        var status = await provider.GetStatusAsync();

        Assert.IsTrue(status.IsInstalled);
        Assert.AreEqual(Path.GetFullPath(exe), status.ExecutablePath);
    }

    [TestMethod]
    public void Endpoint_is_exposed_in_status_options()
    {
        using var provider = Provider(FakeHandler.Down(), o => o.Endpoint = new Uri("http://10.0.0.5:11500/"));

        Assert.AreEqual("http://10.0.0.5:11500/", provider.Options.Endpoint.ToString());
    }
}

[TestClass]
public class OllamaProviderModelTests
{
    private static OllamaProvider Provider(FakeHandler handler, bool autoStart = false)
    {
        var options = new OllamaOptions { AutoStartServer = autoStart, ExecutablePath = "/tnagy/missing/ollama" };
        return new OllamaProvider(options, httpClient: new HttpClient(handler));
    }

    [TestMethod]
    public async Task ListModels_of_existing_server_maps_details_from_v1_models()
    {
        var handler = FakeHandler.OllamaWith(r => r.RequestUri!.AbsolutePath == "/v1/models"
            ? FakeHandler.Json("""
                {"object":"list","data":[{"id":"llama3.2:latest","object":"model",
                  "details":{"family":"llama","parameter_size":"3.2B","quantization_level":"Q4_K_M"}}]}
                """)
            : null);
        using var provider = Provider(handler);

        var models = await provider.ListModelsAsync();

        var model = models.Single();
        Assert.AreEqual("llama3.2:latest", model.Name);
        Assert.AreEqual("llama", model.Family);
        Assert.AreEqual("3.2B", model.ParameterSize);
        Assert.AreEqual("Q4_K_M", model.Quantization);
        CollectionAssert.Contains(handler.Requests, "GET /v1/models");
        CollectionAssert.DoesNotContain(handler.Requests, "GET /api/tags");
    }

    [TestMethod]
    public async Task ListModels_returns_empty_list_when_no_models()
    {
        using var provider = Provider(FakeHandler.OllamaWith(_ => FakeHandler.Json("{}")));

        var models = await provider.ListModelsAsync();

        Assert.AreEqual(0, models.Count);
    }

    [TestMethod]
    public async Task ListModels_tolerates_missing_details()
    {
        using var provider = Provider(FakeHandler.OllamaWith(_ => FakeHandler.Json("""{"data":[{"id":"tiny"}]}""")));

        var model = (await provider.ListModelsAsync()).Single();

        Assert.AreEqual("tiny", model.Name);
        Assert.IsNull(model.Family);
        Assert.IsNull(model.ParameterSize);
        Assert.IsNull(model.Quantization);
    }

    [TestMethod]
    public async Task ListModels_throws_LocalAIException_with_server_error_message()
    {
        using var provider = Provider(FakeHandler.OllamaWith(_ => FakeHandler.Json("""{"error":"server exploded"}""", HttpStatusCode.InternalServerError)));

        var ex = await Assert.ThrowsAsync<LocalAIException>(() => provider.ListModelsAsync());

        StringAssert.Contains(ex.Message, "server exploded");
        StringAssert.Contains(ex.Message, "500");
    }

    [TestMethod]
    public async Task ListModels_uses_raw_body_when_error_is_not_json()
    {
        using var provider = Provider(FakeHandler.OllamaWith(_ => FakeHandler.Json("plain failure", HttpStatusCode.BadGateway)));

        var ex = await Assert.ThrowsAsync<LocalAIException>(() => provider.ListModelsAsync());

        StringAssert.Contains(ex.Message, "plain failure");
    }

    [TestMethod]
    public async Task ListModels_fails_fast_when_server_is_down_and_auto_start_is_off()
    {
        using var provider = Provider(FakeHandler.Down());

        await Assert.ThrowsAsync<ProviderUnavailableException>(() => provider.ListModelsAsync());
    }

    [TestMethod]
    public async Task PullModel_yields_every_progress_line_in_order()
    {
        var ndjson = """
            {"status":"pulling manifest"}
            {"status":"downloading","digest":"sha256:1","total":100,"completed":25}

            {"status":"downloading","digest":"sha256:1","total":100,"completed":100}
            {"status":"success"}
            """;
        var handler = FakeHandler.OllamaWith(r => r.RequestUri!.AbsolutePath == "/api/pull" ? FakeHandler.Json(ndjson) : null);
        using var provider = Provider(handler);

        var progress = new List<PullProgress>();
        await foreach (var p in provider.PullModelAsync("llama3.2"))
        {
            progress.Add(p);
        }

        Assert.AreEqual(4, progress.Count);
        Assert.AreEqual("pulling manifest", progress[0].Status);
        Assert.AreEqual(0.25, progress[1].Fraction);
        Assert.AreEqual(1.0, progress[2].Fraction);
        Assert.IsTrue(progress[3].IsComplete);
        Assert.AreEqual("POST /api/pull", handler.Requests.Last());
        StringAssert.Contains(handler.Bodies.Single(), "\"stream\":true");
    }

    [TestMethod]
    public async Task PullModel_throws_when_stream_contains_error_line()
    {
        var handler = FakeHandler.OllamaWith(r => r.RequestUri!.AbsolutePath == "/api/pull"
            ? FakeHandler.Json("""{"status":"pulling manifest"}""" + "\n" + """{"error":"model not found"}""")
            : null);
        using var provider = Provider(handler);

        var ex = await Assert.ThrowsAsync<LocalAIException>(async () =>
        {
            await foreach (var _ in provider.PullModelAsync("nope")) { }
        });

        StringAssert.Contains(ex.Message, "model not found");
        StringAssert.Contains(ex.Message, "nope");
    }

    [TestMethod]
    public async Task PullModel_rejects_blank_model_name()
    {
        using var provider = Provider(FakeHandler.OllamaWith(_ => null));

        await Assert.ThrowsAsync<ArgumentException>(async () =>
        {
            await foreach (var _ in provider.PullModelAsync("  ")) { }
        });
    }

    [TestMethod]
    public async Task DeleteModel_sends_delete_with_model_name()
    {
        var handler = FakeHandler.OllamaWith(r => r.RequestUri!.AbsolutePath == "/api/delete" ? new HttpResponseMessage(HttpStatusCode.OK) : null);
        using var provider = Provider(handler);

        await provider.DeleteModelAsync("llama3.2");

        Assert.AreEqual("DELETE /api/delete", handler.Requests.Last());
        StringAssert.Contains(handler.Bodies.Single(), "\"model\":\"llama3.2\"");
    }

    [TestMethod]
    public async Task DeleteModel_throws_for_unknown_model()
    {
        var handler = FakeHandler.OllamaWith(r => r.RequestUri!.AbsolutePath == "/api/delete"
            ? FakeHandler.Json("""{"error":"model 'x' not found"}""", HttpStatusCode.NotFound)
            : null);
        using var provider = Provider(handler);

        var ex = await Assert.ThrowsAsync<LocalAIException>(() => provider.DeleteModelAsync("x"));

        StringAssert.Contains(ex.Message, "not found");
    }

    [TestMethod]
    public async Task DeleteModel_rejects_blank_name()
    {
        using var provider = Provider(FakeHandler.OllamaWith(_ => null));

        await Assert.ThrowsAsync<ArgumentException>(() => provider.DeleteModelAsync(""));
    }

    [TestMethod]
    public async Task EnsureServer_with_auto_start_off_throws_when_down()
    {
        using var provider = Provider(FakeHandler.Down(), autoStart: false);

        var ex = await Assert.ThrowsAsync<ProviderUnavailableException>(() => provider.ListModelsAsync());

        StringAssert.Contains(ex.Message, "not reachable");
    }

    [TestMethod]
    public async Task StartAsync_returns_immediately_when_server_already_responds()
    {
        var handler = FakeHandler.OllamaWith(_ => null);
        using var provider = Provider(handler, autoStart: true);

        await provider.StartAsync();

        CollectionAssert.AreEqual(new[] { "GET /api/version" }, handler.Requests.ToArray());
    }

    [TestMethod]
    public async Task StartAsync_refuses_to_start_a_remote_endpoint()
    {
        var options = new OllamaOptions { Endpoint = new Uri("http://192.168.1.50:11434/"), ExecutablePath = "/tnagy/missing/ollama" };
        using var provider = new OllamaProvider(options, httpClient: new HttpClient(FakeHandler.Down()));

        var ex = await Assert.ThrowsAsync<ProviderUnavailableException>(() => provider.StartAsync());

        StringAssert.Contains(ex.Message, "local endpoints");
    }

    [TestMethod]
    public async Task StartAsync_throws_not_installed_when_server_down_and_no_executable()
    {
        var options = new OllamaOptions { ExecutablePath = "/tnagy/missing/ollama" };
        using var provider = new OllamaProvider(options, httpClient: new HttpClient(FakeHandler.Down()));

        await Assert.ThrowsAsync<ProviderNotInstalledException>(() => provider.StartAsync());
    }

    [TestMethod]
    public async Task StartAsync_cancellation_is_honoured()
    {
        var options = new OllamaOptions { ExecutablePath = "/tnagy/missing/ollama" };
        using var provider = new OllamaProvider(options, httpClient: new HttpClient(FakeHandler.Down()));
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAsync<OperationCanceledException>(() => provider.StartAsync(cts.Token));
    }

    [TestMethod]
    public void CreateChatClient_returns_client_for_model()
    {
        using var provider = new OllamaProvider(new OllamaOptions { AutoStartServer = false }, httpClient: new HttpClient(FakeHandler.Down()));

        var chat = provider.CreateChatClient("llama3.2");

        Assert.IsNotNull(chat);
        Assert.IsInstanceOfType<IChatClient>(chat);
    }

    [TestMethod]
    public void CreateEmbeddingGenerator_returns_generator_for_model()
    {
        using var provider = new OllamaProvider(new OllamaOptions { AutoStartServer = false }, httpClient: new HttpClient(FakeHandler.Down()));

        var generator = provider.CreateEmbeddingGenerator("nomic-embed-text");

        Assert.IsNotNull(generator);
    }

    [TestMethod]
    public void CreateChatClient_rejects_blank_model()
    {
        using var provider = new OllamaProvider(httpClient: new HttpClient(FakeHandler.Down()));

        Assert.ThrowsException<ArgumentException>(() => provider.CreateChatClient(" "));
    }

    [TestMethod]
    public void CreateEmbeddingGenerator_rejects_blank_model()
    {
        using var provider = new OllamaProvider(httpClient: new HttpClient(FakeHandler.Down()));

        Assert.ThrowsException<ArgumentException>(() => provider.CreateEmbeddingGenerator(""));
    }

    [TestMethod]
    public void Dispose_is_idempotent_and_does_not_dispose_injected_client()
    {
        var http = new HttpClient(FakeHandler.Down());
        var provider = new OllamaProvider(httpClient: http);

        provider.Dispose();
        provider.Dispose();

        // The injected client is still usable because the provider does not own it.
        Assert.AreEqual(TimeSpan.FromSeconds(100), http.Timeout);
    }
}

[TestClass]
public class OllamaProviderInstallTests
{
    private static OllamaProvider Provider(IEnumerable<IPackageManager> managers, Dictionary<string, string>? packageIds = null, string? executable = null)
    {
        var options = new OllamaOptions
        {
            AutoStartServer = false,
            ExecutablePath = executable ?? "/tnagy/missing/ollama",
            PackageManagers = managers.ToList(),
            PackageIds = packageIds ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["fake"] = "ollama-pkg" },
        };
        return new OllamaProvider(options, httpClient: new HttpClient(FakeHandler.Down()));
    }

    private static Mock<IPackageManager> Manager(string name = "fake", bool supported = true, bool available = true)
    {
        var manager = new Mock<IPackageManager>();
        manager.SetupGet(m => m.Name).Returns(name);
        manager.SetupGet(m => m.IsSupportedOnCurrentPlatform).Returns(supported);
        manager.Setup(m => m.IsAvailableAsync(It.IsAny<CancellationToken>())).ReturnsAsync(available);
        return manager;
    }

    [TestMethod]
    public async Task Install_is_noop_when_executable_already_present()
    {
        using var dir = new TempDirectory();
        var exe = dir.File("ollama");
        File.WriteAllText(exe, "x");
        var manager = Manager();
        using var provider = Provider([manager.Object], executable: exe);

        var result = await provider.InstallAsync();

        Assert.IsTrue(result.Succeeded);
        Assert.IsNull(result.Method);
        Assert.AreEqual(Path.GetFullPath(exe), result.ExecutablePath);
        manager.Verify(m => m.InstallAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [TestMethod]
    public async Task Install_uses_first_available_manager_and_reports_method()
    {
        using var dir = new TempDirectory();
        var exe = dir.File("ollama");
        var manager = Manager();
        manager.Setup(m => m.InstallAsync("ollama-pkg", It.IsAny<CancellationToken>()))
            .Callback(() => File.WriteAllText(exe, "x"))
            .ReturnsAsync(new ProcessResult(0, "done", ""));
        using var provider = Provider([manager.Object], executable: exe);

        var result = await provider.InstallAsync();

        Assert.IsTrue(result.Succeeded);
        Assert.AreEqual("fake", result.Method);
        StringAssert.Contains(result.Message, "ollama-pkg");
        Assert.AreEqual(exe, result.ExecutablePath);
        manager.Verify(m => m.InstallAsync("ollama-pkg", It.IsAny<CancellationToken>()), Times.Once);
    }

    [TestMethod]
    public async Task Install_skips_unsupported_managers()
    {
        using var dir = new TempDirectory();
        var exe = dir.File("ollama");
        var unsupported = Manager("unsupported", supported: false);
        var supported = Manager();
        supported.Setup(m => m.InstallAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback(() => File.WriteAllText(exe, "x"))
            .ReturnsAsync(new ProcessResult(0, "", ""));
        using var provider = Provider([unsupported.Object, supported.Object], new Dictionary<string, string>
        {
            ["unsupported"] = "x",
            ["fake"] = "ollama-pkg",
        }, executable: exe);

        var result = await provider.InstallAsync();

        Assert.AreEqual("fake", result.Method);
        unsupported.Verify(m => m.IsAvailableAsync(It.IsAny<CancellationToken>()), Times.Never);
        unsupported.Verify(m => m.InstallAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [TestMethod]
    public async Task Install_skips_managers_without_a_package_id()
    {
        var manager = Manager(name: "fake");
        using var provider = Provider([manager.Object], packageIds: new Dictionary<string, string>());

        var result = await provider.InstallAsync();

        Assert.IsFalse(result.Succeeded);
        manager.Verify(m => m.InstallAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [TestMethod]
    public async Task Install_records_unavailable_manager_in_message()
    {
        var manager = Manager(available: false);
        using var provider = Provider([manager.Object]);

        var result = await provider.InstallAsync();

        Assert.IsFalse(result.Succeeded);
        StringAssert.Contains(result.Message, "fake is not available");
        manager.Verify(m => m.InstallAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [TestMethod]
    public async Task Install_reports_non_zero_exit_with_stderr()
    {
        var manager = Manager();
        manager.Setup(m => m.InstallAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProcessResult(5, "", "access denied"));
        using var provider = Provider([manager.Object]);

        var result = await provider.InstallAsync();

        Assert.IsFalse(result.Succeeded);
        StringAssert.Contains(result.Message, "exited with code 5");
        StringAssert.Contains(result.Message, "access denied");
    }

    [TestMethod]
    public async Task Install_falls_back_to_stdout_when_stderr_is_empty()
    {
        var manager = Manager();
        manager.Setup(m => m.InstallAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProcessResult(1, "only stdout", ""));
        using var provider = Provider([manager.Object]);

        var result = await provider.InstallAsync();

        StringAssert.Contains(result.Message, "only stdout");
    }

    [TestMethod]
    public async Task Install_continues_when_manager_throws()
    {
        var failing = Manager(name: "failing");
        failing.Setup(m => m.InstallAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("no such tool"));
        var working = Manager();
        using var dir = new TempDirectory();
        var exe = dir.File("ollama");
        working.Setup(m => m.InstallAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback(() => File.WriteAllText(exe, "x"))
            .ReturnsAsync(new ProcessResult(0, "", ""));
        using var provider = Provider([failing.Object, working.Object], new Dictionary<string, string>
        {
            ["failing"] = "a",
            ["fake"] = "b",
        }, executable: exe);

        var result = await provider.InstallAsync();

        Assert.IsTrue(result.Succeeded);
        Assert.AreEqual("fake", result.Method);
    }

    [TestMethod]
    public async Task Install_reports_failure_when_manager_succeeds_but_binary_is_missing()
    {
        var manager = Manager();
        manager.Setup(m => m.InstallAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProcessResult(0, "", ""));
        using var provider = Provider([manager.Object]);

        var result = await provider.InstallAsync();

        Assert.IsFalse(result.Succeeded);
        StringAssert.Contains(result.Message, "reported success but Ollama was not found");
    }

    [TestMethod]
    public async Task Install_without_any_manager_points_to_manual_download()
    {
        using var provider = Provider([]);

        var result = await provider.InstallAsync();

        Assert.IsFalse(result.Succeeded);
        StringAssert.Contains(result.Message, "https://ollama.com/download");
    }

    [TestMethod]
    public async Task Install_cancellation_propagates()
    {
        var manager = Manager();
        manager.Setup(m => m.InstallAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new OperationCanceledException());
        using var provider = Provider([manager.Object]);

        await Assert.ThrowsAsync<OperationCanceledException>(() => provider.InstallAsync());
    }
}

[TestClass]
public class OllamaServerProcessTests
{
    [TestMethod]
    public void Start_with_missing_executable_throws_win32_exception()
    {
        Assert.ThrowsException<System.ComponentModel.Win32Exception>(() =>
            OllamaServerProcessStarter.Start("/tnagy/definitely/missing/ollama"));
    }

    /// <summary>Exposes the internal starter for the test without spawning a server.</summary>
    private static class OllamaServerProcessStarter
    {
        public static void Start(string executable) =>
            _ = TNagy.AIRuntime.ServerProcess.Start(executable, ["serve"], new Dictionary<string, string>());
    }
}
