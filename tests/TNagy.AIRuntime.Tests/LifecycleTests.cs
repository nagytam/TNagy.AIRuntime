using System.Net;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TNagy.AIRuntime.Internal;
using TNagy.AIRuntime.LlamaCpp;
using TNagy.AIRuntime.Ollama;
using TNagy.AIRuntime.OpenAICompatible;

namespace TNagy.AIRuntime.Tests;

internal static class Assert2
{
    /// <summary>Runs an async action and returns the exception of type T, failing when none is thrown.</summary>
    public static async Task<T> ThrowsAsync<T>(Func<Task> action) where T : Exception
    {
        try
        {
            await action();
        }
        catch (T ex)
        {
            return ex;
        }

        Assert.Fail($"Expected {typeof(T).Name}.");
        return null!;
    }

    public static async Task Drain<T>(IAsyncEnumerable<T> items)
    {
        await foreach (var _ in items)
        {
        }
    }
}

[TestClass]
public class IdleMonitorTests
{
    [TestMethod]
    public async Task Calls_onIdle_after_timeout_but_not_while_a_request_is_in_flight()
    {
        var calls = 0;
        using var monitor = new IdleMonitor(TimeSpan.FromMilliseconds(200), () =>
        {
            Interlocked.Increment(ref calls);
            return Task.CompletedTask;
        }, NullLogger.Instance);

        using (monitor.Begin())
        {
            monitor.Arm();
            await Task.Delay(500);
            Assert.AreEqual(0, Volatile.Read(ref calls));
        }

        await Task.Delay(700);
        monitor.Disarm();

        Assert.IsTrue(Volatile.Read(ref calls) >= 1);
    }

    [TestMethod]
    public void Rejects_non_positive_timeout()
    {
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new IdleMonitor(TimeSpan.Zero, () => Task.CompletedTask, NullLogger.Instance));
    }

    [TestMethod]
    public void IsIdle_is_false_while_a_request_is_in_flight()
    {
        using var monitor = new IdleMonitor(TimeSpan.Zero + TimeSpan.FromMilliseconds(1), () => Task.CompletedTask, NullLogger.Instance);
        using (monitor.Begin())
        {
            Thread.Sleep(5);
            Assert.IsFalse(monitor.IsIdle);
        }
    }
}

[TestClass]
public class DiskSpaceTests
{
    [TestMethod]
    public void Require_throws_when_free_space_is_below_requirement_plus_margin()
    {
        var storage = new StorageInfo("/models", TotalBytes: 1000, FreeBytes: 100);

        var ex = Assert.ThrowsExactly<InsufficientDiskSpaceException>(() => DiskSpace.Require(storage, 50));

        Assert.AreEqual(100, ex.FreeBytes);
        Assert.AreEqual("/models", ex.Path);
    }

    [TestMethod]
    public void Require_passes_when_space_is_plenty()
    {
        var storage = new StorageInfo("/models", TotalBytes: 10L << 30, FreeBytes: 10L << 30);

        DiskSpace.Require(storage, 1);
    }

    [TestMethod]
    public void MeasureDirectory_separates_models_from_partial_downloads()
    {
        using var dir = new TempDirectory();
        File.WriteAllBytes(dir.File("a.gguf"), new byte[10]);
        File.WriteAllBytes(dir.File("b.gguf.part"), new byte[5]);
        File.WriteAllBytes(dir.File("c-partial"), new byte[3]);

        var (models, partial) = DiskSpace.MeasureDirectory(dir.Path);

        Assert.AreEqual(10, models);
        Assert.AreEqual(8, partial);
    }

    [TestMethod]
    public void MeasureDirectory_is_zero_for_missing_directory()
    {
        var (models, partial) = DiskSpace.MeasureDirectory(Path.Combine(Path.GetTempPath(), "tnagy-missing-" + Guid.NewGuid()));

        Assert.AreEqual(0, models);
        Assert.AreEqual(0, partial);
    }

    [TestMethod]
    public void Query_reports_space_for_a_path_that_does_not_exist_yet()
    {
        var info = DiskSpace.Query(Path.Combine(Path.GetTempPath(), "tnagy-new-" + Guid.NewGuid(), "models"));

        Assert.IsTrue(info.TotalBytes > 0);
        Assert.IsTrue(info.FreeBytes >= 0);
    }

    [TestMethod]
    public void SystemMemory_reports_total_memory()
    {
        var memory = SystemMemory.Query();

        Assert.IsTrue(memory.TotalBytes > 0);
        Assert.IsTrue(memory.AvailableBytes is null || memory.AvailableBytes <= memory.TotalBytes);
    }
}

[TestClass]
public class OpenAIEndpointManagerTests
{
    private static OpenAICompatibleOptions Options(string id, string url = "http://localhost:1234/v1") =>
        new(id, id.ToUpperInvariant(), new Uri(url), "secret");

    [TestMethod]
    public void Add_exposes_provider_and_raises_change()
    {
        using var manager = new OpenAIEndpointManager();
        var changes = new List<OpenAIEndpointChange>();
        manager.Changed += changes.Add;

        var provider = manager.Add(Options("lm"));

        Assert.AreEqual("lm", provider.Id);
        Assert.IsTrue(manager.Contains("lm"));
        Assert.AreSame(provider, manager.TryGetProvider("lm"));
        Assert.AreEqual(1, manager.Endpoints.Count);
        Assert.AreEqual(new OpenAIEndpointChange("lm", OpenAIEndpointChangeKind.Added), changes.Single());
    }

    [TestMethod]
    public void Add_rejects_duplicate_and_reserved_ids()
    {
        using var manager = new OpenAIEndpointManager(reservedIds: ["ollama"]);
        manager.Add(Options("lm"));

        Assert.ThrowsExactly<ArgumentException>(() => manager.Add(Options("lm")));
        Assert.ThrowsExactly<ArgumentException>(() => manager.Add(Options("OLLAMA")));
    }

    [TestMethod]
    public void Update_replaces_the_provider_and_requires_existing_id()
    {
        using var manager = new OpenAIEndpointManager();
        var first = manager.Add(Options("lm"));

        var second = manager.Update(Options("lm", "http://other:9999/v1"));

        Assert.AreNotSame(first, second);
        Assert.AreSame(second, manager.TryGetProvider("lm"));
        Assert.AreEqual("http://other:9999/v1", manager.Endpoints.Single().Endpoint.ToString());
        Assert.ThrowsExactly<KeyNotFoundException>(() => manager.Update(Options("missing")));
    }

    [TestMethod]
    public void AddOrUpdate_adds_then_updates()
    {
        using var manager = new OpenAIEndpointManager();

        var added = manager.AddOrUpdate(Options("lm"));
        var updated = manager.AddOrUpdate(Options("lm", "http://x/v1"));

        Assert.AreNotSame(added, updated);
        Assert.AreEqual(1, manager.Providers.Count);
    }

    [TestMethod]
    public void Remove_reports_whether_an_endpoint_existed()
    {
        using var manager = new OpenAIEndpointManager();
        manager.Add(Options("lm"));
        var removed = new List<OpenAIEndpointChange>();
        manager.Changed += removed.Add;

        Assert.IsTrue(manager.Remove("lm"));
        Assert.IsFalse(manager.Remove("lm"));
        Assert.IsNull(manager.TryGetProvider("lm"));
        Assert.AreEqual(OpenAIEndpointChangeKind.Removed, removed.Single().Kind);
    }

    [TestMethod]
    public void Dispose_blocks_further_changes()
    {
        var manager = new OpenAIEndpointManager();
        manager.Dispose();

        Assert.ThrowsExactly<ObjectDisposedException>(() => manager.Add(Options("lm")));
    }
}

[TestClass]
public class LocalAIRuntimeEndpointTests
{
    [TestMethod]
    public void Builder_endpoints_are_found_by_GetProvider_and_listed()
    {
        using var runtime = LocalAIRuntime.CreateBuilder()
            .AddOllama(o => o.AutoStartServer = false)
            .AddOpenAICompatible("lm", "LM Studio", new Uri("http://localhost:1234/v1"))
            .Build();

        Assert.IsInstanceOfType<OpenAICompatibleProvider>(runtime.GetProvider("lm"));
        Assert.AreEqual(2, runtime.Providers.Count);
    }

    [TestMethod]
    public void Endpoints_added_after_build_are_visible_and_removable()
    {
        using var runtime = LocalAIRuntime.CreateBuilder().Build();

        runtime.OpenAIEndpoints.Add(new OpenAICompatibleOptions("vllm", "vLLM", new Uri("http://localhost:8000/v1")));
        Assert.IsNotNull(runtime.GetProvider("vllm"));

        runtime.OpenAIEndpoints.Remove("vllm");
        Assert.ThrowsExactly<LocalAIException>(() => runtime.GetProvider("vllm"));
    }

    [TestMethod]
    public void Builder_rejects_endpoint_with_a_built_in_id()
    {
        Assert.ThrowsExactly<ArgumentException>(() => LocalAIRuntime.CreateBuilder()
            .AddOllama()
            .AddOpenAICompatible("ollama", "Clash", new Uri("http://localhost:1/v1"))
            .Build());
    }

    [TestMethod]
    public void GetLifecycle_returns_managed_providers_and_rejects_endpoints()
    {
        using var runtime = LocalAIRuntime.CreateBuilder()
            .AddOllama()
            .AddLlamaCpp()
            .AddOpenAICompatible("lm", "LM Studio", new Uri("http://localhost:1234/v1"))
            .Build();

        Assert.IsInstanceOfType<OllamaProvider>(runtime.GetLifecycle("ollama"));
        Assert.IsInstanceOfType<LlamaCppProvider>(runtime.GetLifecycle("llamacpp"));
        Assert.ThrowsExactly<LocalAIException>(() => runtime.GetLifecycle("lm"));
    }

    [TestMethod]
    public void Several_providers_can_be_registered_side_by_side()
    {
        using var runtime = LocalAIRuntime.CreateBuilder()
            .AddOllama()
            .AddLlamaCpp()
            .Build();

        CollectionAssert.AreEquivalent(new[] { "ollama", "llamacpp" }, runtime.Providers.Select(p => p.Id).ToArray());
    }
}

[TestClass]
public class OllamaLifecycleTests
{
    private static OllamaProvider Provider(FakeHandler handler, string? modelsDirectory = null)
    {
        var options = new OllamaOptions { AutoStartServer = false, ExecutablePath = "/tnagy/missing/ollama", ModelsDirectory = modelsDirectory };
        return new OllamaProvider(options, httpClient: new HttpClient(handler));
    }

    [TestMethod]
    public async Task ListLoadedModels_reports_system_memory_as_size_minus_vram()
    {
        var handler = FakeHandler.OllamaWith(r => r.RequestUri!.AbsolutePath == "/api/ps"
            ? FakeHandler.Json("""{"models":[{"name":"llama3.2:latest","size":3000,"size_vram":1000,"expires_at":"2026-12-21T10:00:00Z"}]}""")
            : null);
        using var provider = Provider(handler);

        var loaded = (await provider.ListLoadedModelsAsync()).Single();

        Assert.AreEqual("llama3.2:latest", loaded.Name);
        Assert.AreEqual(3000, loaded.SizeBytes);
        Assert.AreEqual(1000, loaded.SizeVramBytes);
        Assert.AreEqual(2000, loaded.SystemMemoryBytes);
        Assert.IsNotNull(loaded.ExpiresAt);
    }

    [TestMethod]
    public async Task ListLoadedModels_is_empty_when_server_is_down()
    {
        using var provider = Provider(FakeHandler.Down());

        Assert.AreEqual(0, (await provider.ListLoadedModelsAsync()).Count);
    }

    [TestMethod]
    public async Task LoadModel_sends_generate_without_prompt_and_keep_alive_seconds()
    {
        var handler = FakeHandler.OllamaWith(r => r.RequestUri!.AbsolutePath == "/api/generate"
            ? FakeHandler.Json("""{"model":"llama3.2","done":true}""")
            : null);
        using var provider = Provider(handler);

        await provider.LoadModelAsync("llama3.2", TimeSpan.FromMinutes(5));

        var body = handler.Bodies.Single();
        StringAssert.Contains(body, "\"model\":\"llama3.2\"");
        StringAssert.Contains(body, "\"keep_alive\":\"300\"");
        Assert.IsFalse(body.Contains("prompt", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task LoadModel_rounds_a_sub_second_keep_alive_up_so_the_model_is_not_unloaded_at_once()
    {
        var handler = FakeHandler.OllamaWith(r => r.RequestUri!.AbsolutePath == "/api/generate"
            ? FakeHandler.Json("""{"model":"llama3.2","done":true}""")
            : null);
        using var provider = Provider(handler);

        await provider.LoadModelAsync("llama3.2", TimeSpan.FromMilliseconds(400));

        StringAssert.Contains(handler.Bodies.Single(), "\"keep_alive\":\"1\"");
    }

    [TestMethod]
    public async Task UnloadModel_sends_keep_alive_zero()
    {
        var handler = FakeHandler.OllamaWith(r => r.RequestUri!.AbsolutePath == "/api/generate"
            ? FakeHandler.Json("""{"model":"llama3.2","done":true}""")
            : null);
        using var provider = Provider(handler);

        await provider.UnloadModelAsync("llama3.2");

        StringAssert.Contains(handler.Bodies.Single(), "\"keep_alive\":\"0\"");
    }

    [TestMethod]
    public async Task UnloadModel_does_nothing_when_server_is_down()
    {
        var handler = FakeHandler.Down();
        using var provider = Provider(handler);

        await provider.UnloadModelAsync("llama3.2");

        CollectionAssert.DoesNotContain(handler.Requests, "POST /api/generate");
    }

    [TestMethod]
    public async Task LoadModel_surfaces_server_error_message()
    {
        var handler = FakeHandler.OllamaWith(r => r.RequestUri!.AbsolutePath == "/api/generate"
            ? FakeHandler.Json("""{"error":"model not found"}""")
            : null);
        using var provider = Provider(handler);

        var ex = await Assert2.ThrowsAsync<LocalAIException>(() => provider.LoadModelAsync("missing"));

        StringAssert.Contains(ex.Message, "model not found");
    }

    [TestMethod]
    public async Task GetStorageInfo_counts_model_and_partial_bytes_in_models_directory()
    {
        using var dir = new TempDirectory();
        File.WriteAllBytes(dir.File("blob"), new byte[100]);
        File.WriteAllBytes(dir.File("blob-partial"), new byte[40]);
        using var provider = Provider(FakeHandler.Down(), dir.Path);
        provider.StorageProbe = path => new StorageInfo(path, TotalBytes: 1000, FreeBytes: 500);

        var storage = await provider.GetStorageInfoAsync();

        Assert.AreEqual(500, storage.FreeBytes);
        Assert.AreEqual(100, storage.ModelBytes);
        Assert.AreEqual(40, storage.PartialDownloadBytes);
    }

    [TestMethod]
    public async Task Pull_stops_with_InsufficientDiskSpace_when_layer_does_not_fit()
    {
        var handler = FakeHandler.OllamaWith(r => r.RequestUri!.AbsolutePath == "/api/pull"
            ? FakeHandler.Json("""{"status":"pulling abc","total":5000000000,"completed":0}""")
            : null);
        using var dir = new TempDirectory();
        using var provider = Provider(handler, dir.Path);
        provider.StorageProbe = path => new StorageInfo(path, TotalBytes: 10L << 30, FreeBytes: 1L << 30);

        var ex = await Assert2.ThrowsAsync<InsufficientDiskSpaceException>(() => Assert2.Drain(provider.PullModelAsync("llama3.2")));

        Assert.AreEqual(1L << 30, ex.FreeBytes);
    }

    [TestMethod]
    public async Task Pull_continues_when_layer_fits()
    {
        var handler = FakeHandler.OllamaWith(r => r.RequestUri!.AbsolutePath == "/api/pull"
            ? FakeHandler.Json("""{"status":"pulling abc","total":1000,"completed":0}""")
            : null);
        using var dir = new TempDirectory();
        using var provider = Provider(handler, dir.Path);
        provider.StorageProbe = path => new StorageInfo(path, TotalBytes: 10L << 30, FreeBytes: 10L << 30);

        var progress = new List<PullProgress>();
        await foreach (var p in provider.PullModelAsync("llama3.2"))
        {
            progress.Add(p);
        }

        Assert.AreEqual(1, progress.Count);
    }

    [TestMethod]
    public async Task GetMemoryInfo_reports_system_memory()
    {
        using var provider = Provider(FakeHandler.Down());

        var memory = await provider.GetMemoryInfoAsync();

        Assert.IsTrue(memory.TotalBytes > 0);
    }

    [TestMethod]
    public async Task StopAsync_returns_false_when_provider_started_no_server()
    {
        using var provider = Provider(FakeHandler.Down());

        Assert.IsFalse(await provider.StopAsync());
    }

    [TestMethod]
    public async Task RestartAsync_refuses_to_restart_a_server_it_did_not_start()
    {
        var handler = FakeHandler.OllamaWith(_ => null);
        using var provider = Provider(handler);

        await Assert2.ThrowsAsync<ProviderUnavailableException>(() => provider.RestartAsync());
    }
}

[TestClass]
public class LlamaCppProviderTests
{
    private static LlamaCppProvider Provider(string modelsDirectory, FakeHandler? handler = null, string? executable = null)
    {
        var options = new LlamaCppOptions
        {
            ModelsDirectory = modelsDirectory,
            ExecutablePath = executable ?? "/tnagy/missing/llama-server",
            AutoStartServer = false,
        };
        return new LlamaCppProvider(options, httpClient: new HttpClient(handler ?? FakeHandler.Down()));
    }

    [TestMethod]
    public void Options_default_port_and_package_ids()
    {
        var options = new LlamaCppOptions();

        Assert.AreEqual("http://127.0.0.1:8080/", options.Endpoint.ToString());
        Assert.AreEqual("llama.cpp", options.PackageIds["brew"]);
        Assert.AreEqual("ggml.llamacpp", options.PackageIds["winget"]);
        Assert.IsFalse(string.IsNullOrWhiteSpace(options.ModelsDirectory));
    }

    [TestMethod]
    public async Task Status_reports_not_installed_and_not_running()
    {
        using var dir = new TempDirectory();
        using var provider = Provider(dir.Path);

        var status = await provider.GetStatusAsync();

        Assert.IsFalse(status.IsInstalled);
        Assert.IsFalse(status.IsRunning);
    }

    [TestMethod]
    public async Task Status_reports_running_when_health_is_ok()
    {
        using var dir = new TempDirectory();
        var handler = new FakeHandler(r => r.RequestUri!.AbsolutePath == "/health" ? FakeHandler.Json("""{"status":"ok"}""") : FakeHandler.NotFound());
        using var provider = Provider(dir.Path, handler);

        var status = await provider.GetStatusAsync();

        Assert.IsTrue(status.IsRunning);
    }

    [TestMethod]
    public async Task ListModels_finds_gguf_files_recursively_and_ignores_others()
    {
        using var dir = new TempDirectory();
        Directory.CreateDirectory(dir.File("sub"));
        File.WriteAllBytes(dir.File("a.gguf"), new byte[7]);
        File.WriteAllBytes(Path.Combine(dir.Path, "sub", "b.gguf"), new byte[3]);
        File.WriteAllText(dir.File("notes.txt"), "x");
        using var provider = Provider(dir.Path);

        var models = await provider.ListModelsAsync();

        CollectionAssert.AreEqual(new[] { "a.gguf", Path.Combine("sub", "b.gguf") }, models.Select(m => m.Name).ToArray());
        Assert.AreEqual(7, models[0].SizeBytes);
    }

    [TestMethod]
    public async Task GetStorageInfo_counts_models_and_partial_downloads()
    {
        using var dir = new TempDirectory();
        File.WriteAllBytes(dir.File("a.gguf"), new byte[20]);
        File.WriteAllBytes(dir.File("b.gguf.part"), new byte[6]);
        using var provider = Provider(dir.Path);
        provider.StorageProbe = path => new StorageInfo(path, TotalBytes: 100, FreeBytes: 50);

        var storage = await provider.GetStorageInfoAsync();

        Assert.AreEqual(20, storage.ModelBytes);
        Assert.AreEqual(6, storage.PartialDownloadBytes);
        Assert.AreEqual(50, storage.FreeBytes);
    }

    [TestMethod]
    public async Task GetMemoryInfo_uses_the_memory_probe()
    {
        using var dir = new TempDirectory();
        using var provider = Provider(dir.Path);
        provider.MemoryProbe = () => new SystemMemoryInfo(TotalBytes: 16, AvailableBytes: 4);

        var memory = await provider.GetMemoryInfoAsync();

        Assert.AreEqual(4, memory.AvailableBytes);
    }

    [TestMethod]
    public async Task Pull_rejects_names_that_are_not_urls()
    {
        using var dir = new TempDirectory();
        using var provider = Provider(dir.Path);

        await Assert2.ThrowsAsync<LocalAIException>(() => Assert2.Drain(provider.PullModelAsync("llama3.2")));
    }

    [TestMethod]
    public async Task Pull_rejects_urls_that_do_not_end_in_gguf()
    {
        using var dir = new TempDirectory();
        using var provider = Provider(dir.Path);

        await Assert2.ThrowsAsync<LocalAIException>(() => Assert2.Drain(provider.PullModelAsync("https://example.com/model.bin")));
    }

    [TestMethod]
    public async Task Pull_downloads_file_with_progress_and_renames_it_when_complete()
    {
        using var dir = new TempDirectory();
        var handler = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(new byte[] { 1, 2, 3, 4, 5 }),
        });
        using var provider = Provider(dir.Path, handler);
        provider.StorageProbe = path => new StorageInfo(path, TotalBytes: 10L << 30, FreeBytes: 10L << 30);

        var progress = new List<PullProgress>();
        await foreach (var p in provider.PullModelAsync("https://example.com/models/tiny.gguf"))
        {
            progress.Add(p);
        }

        Assert.IsTrue(File.Exists(dir.File("tiny.gguf")));
        Assert.IsFalse(File.Exists(dir.File("tiny.gguf.part")));
        Assert.IsTrue(progress.Last().IsComplete);
        Assert.AreEqual(5, progress.Last().Completed);
        Assert.AreEqual("GET /models/tiny.gguf", handler.Requests.Single());
    }

    [TestMethod]
    public async Task Pull_checks_disk_space_before_downloading()
    {
        using var dir = new TempDirectory();
        var handler = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(new byte[] { 1, 2, 3 }),
        });
        using var provider = Provider(dir.Path, handler);
        provider.StorageProbe = path => new StorageInfo(path, TotalBytes: 100, FreeBytes: 1);

        await Assert2.ThrowsAsync<InsufficientDiskSpaceException>(() =>
            Assert2.Drain(provider.PullModelAsync("https://example.com/models/big.gguf")));

        Assert.IsFalse(File.Exists(dir.File("big.gguf")));
        Assert.IsFalse(File.Exists(dir.File("big.gguf.part")));
    }

    [TestMethod]
    public async Task Pull_reports_http_errors()
    {
        using var dir = new TempDirectory();
        var handler = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        using var provider = Provider(dir.Path, handler);

        var ex = await Assert2.ThrowsAsync<LocalAIException>(() =>
            Assert2.Drain(provider.PullModelAsync("https://example.com/models/none.gguf")));

        StringAssert.Contains(ex.Message, "404");
    }

    [TestMethod]
    public async Task Delete_refuses_files_outside_the_models_directory()
    {
        using var dir = new TempDirectory();
        using var outside = new TempDirectory();
        var file = outside.File("x.gguf");
        File.WriteAllBytes(file, new byte[1]);
        using var provider = Provider(dir.Path);

        await Assert2.ThrowsAsync<LocalAIException>(() => provider.DeleteModelAsync(file));

        Assert.IsTrue(File.Exists(file));
    }

    [TestMethod]
    public async Task Delete_removes_a_model_inside_the_models_directory()
    {
        using var dir = new TempDirectory();
        File.WriteAllBytes(dir.File("m.gguf"), new byte[1]);
        using var provider = Provider(dir.Path);

        await provider.DeleteModelAsync("m.gguf");

        Assert.IsFalse(File.Exists(dir.File("m.gguf")));
    }

    [TestMethod]
    public async Task Delete_works_when_the_models_directory_path_ends_with_a_separator()
    {
        using var dir = new TempDirectory();
        File.WriteAllBytes(dir.File("m.gguf"), new byte[1]);
        using var provider = Provider(dir.Path + Path.DirectorySeparatorChar);

        await provider.DeleteModelAsync("m.gguf");

        Assert.IsFalse(File.Exists(dir.File("m.gguf")));
    }

    [TestMethod]
    public async Task Listed_model_names_are_relative_when_the_models_directory_path_ends_with_a_separator()
    {
        using var dir = new TempDirectory();
        Directory.CreateDirectory(dir.File("sub"));
        File.WriteAllBytes(dir.File(Path.Combine("sub", "m.gguf")), new byte[1]);
        using var provider = Provider(dir.Path + Path.DirectorySeparatorChar);

        var models = await provider.ListModelsAsync();

        Assert.AreEqual(Path.Combine("sub", "m.gguf"), models.Single().Name);
    }

    [TestMethod]
    public async Task LoadModel_fails_for_missing_file_without_starting_anything()
    {
        using var dir = new TempDirectory();
        using var provider = Provider(dir.Path);

        var ex = await Assert2.ThrowsAsync<LocalAIException>(() => provider.LoadModelAsync("missing.gguf"));

        StringAssert.Contains(ex.Message, "missing.gguf");
    }

    [TestMethod]
    public async Task LoadModel_fails_when_llama_server_is_not_installed()
    {
        using var dir = new TempDirectory();
        File.WriteAllBytes(dir.File("m.gguf"), new byte[1]);
        using var provider = Provider(dir.Path);

        await Assert2.ThrowsAsync<ProviderNotInstalledException>(() => provider.LoadModelAsync("m.gguf"));
    }

    [TestMethod]
    public async Task ListLoadedModels_is_empty_and_stop_and_unload_are_noops()
    {
        using var dir = new TempDirectory();
        using var provider = Provider(dir.Path);

        Assert.AreEqual(0, (await provider.ListLoadedModelsAsync()).Count);
        Assert.IsFalse(await provider.StopAsync());
        await provider.UnloadModelAsync("never-loaded.gguf");
    }

    [TestMethod]
    public async Task RestartAsync_refuses_when_a_foreign_server_answers()
    {
        using var dir = new TempDirectory();
        var handler = new FakeHandler(_ => FakeHandler.Json("""{"status":"ok"}"""));
        using var provider = Provider(dir.Path, handler);

        await Assert2.ThrowsAsync<ProviderUnavailableException>(() => provider.RestartAsync());
    }

    [TestMethod]
    public async Task StartAsync_is_noop_without_remembered_models()
    {
        using var dir = new TempDirectory();
        using var provider = Provider(dir.Path);

        await provider.StartAsync();
    }
}
