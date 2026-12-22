using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TNagy.AIRuntime.Internal;
using TNagy.AIRuntime.LlamaCpp;
using TNagy.AIRuntime.Ollama;

namespace TNagy.AIRuntime.Tests;

[TestClass]
public class ResourceGovernorTests
{
    private const long MiB = 1024L * 1024;

    [TestMethod]
    public void Admit_sums_the_models_of_all_owners_and_refuses_the_one_that_exceeds_the_limit()
    {
        var governor = new ResourceGovernor(100);
        governor.Admit("llamacpp", "a.gguf", 60).Complete(60, null);
        governor.Admit("ollama", "b:latest", 30).Complete(30, null);

        var error = Assert.ThrowsExactly<InsufficientModelMemoryException>(() => governor.Admit("mlx", "c", 20));

        Assert.AreEqual(20, error.RequiredBytes);
        Assert.AreEqual(10, error.AvailableBytes);
        Assert.AreEqual(100, error.LimitBytes);
        Assert.AreEqual(90, governor.Snapshot().CommittedBytes);
    }

    [TestMethod]
    public void A_load_that_ends_exactly_at_the_limit_is_allowed()
    {
        var governor = new ResourceGovernor(100);
        governor.Admit("a", "m1", 60);

        governor.Admit("b", "m2", 40);

        Assert.AreEqual(100, governor.Snapshot().CommittedBytes);
    }

    [TestMethod]
    public void A_model_that_is_still_loading_counts_against_the_limit()
    {
        var governor = new ResourceGovernor(100);
        _ = governor.Admit("a", "m1", 80);

        Assert.ThrowsExactly<InsufficientModelMemoryException>(() => governor.Admit("b", "m2", 30));
        Assert.IsTrue(governor.Snapshot().Models.Single().Loading);
    }

    [TestMethod]
    public void Releasing_a_model_frees_its_share_for_another_provider()
    {
        var governor = new ResourceGovernor(100);
        governor.Admit("llamacpp", "a.gguf", 80).Complete(80, null);
        governor.Release("llamacpp", "a.gguf");

        governor.Admit("ollama", "b:latest", 80);

        Assert.AreEqual(80, governor.Snapshot().CommittedBytes);
    }

    [TestMethod]
    public void Abandoning_a_failed_load_frees_its_share()
    {
        var governor = new ResourceGovernor(100);
        var ticket = governor.Admit("llamacpp", "a.gguf", 80);

        ticket.Abandon();

        Assert.AreEqual(0, governor.Snapshot().CommittedBytes);
        governor.Admit("ollama", "b:latest", 100);
    }

    [TestMethod]
    public void A_ticket_cannot_bring_back_a_model_that_was_released()
    {
        var governor = new ResourceGovernor(100);
        var ticket = governor.Admit("llamacpp", "a.gguf", 50);
        governor.Release("llamacpp", "a.gguf");

        ticket.Complete(50, null);

        Assert.AreEqual(0, governor.Snapshot().CommittedBytes);
        Assert.AreEqual(0, governor.Snapshot().Models.Count);
    }

    [TestMethod]
    public void Completing_with_a_larger_size_raises_the_charge_but_never_lowers_it()
    {
        var governor = new ResourceGovernor(1000);
        governor.Admit("ollama", "a:latest", 100).Complete(150, null);
        governor.Admit("ollama", "b:latest", 100).Complete(10, null);

        var models = governor.Snapshot().Models;

        Assert.AreEqual(150, models.Single(m => m.Model == "a:latest").Bytes);
        Assert.AreEqual(100, models.Single(m => m.Model == "b:latest").Bytes);
    }

    [TestMethod]
    public void Parallel_admissions_never_exceed_the_limit()
    {
        var governor = new ResourceGovernor(500);
        var admitted = 0;

        Parallel.For(0, 200, i =>
        {
            try
            {
                governor.Admit($"provider{i % 4}", $"model{i}", 10);
                Interlocked.Increment(ref admitted);
            }
            catch (InsufficientModelMemoryException)
            {
                // Over the limit: refused.
            }
        });

        Assert.AreEqual(50, admitted);
        Assert.AreEqual(500, governor.Snapshot().CommittedBytes);
    }

    [TestMethod]
    public void Reconcile_drops_models_the_platform_no_longer_reports_and_keeps_loads_in_flight()
    {
        var governor = new ResourceGovernor(1000);
        governor.Admit("ollama", "old:latest", 40).Complete(40, null);
        _ = governor.Admit("ollama", "new:latest", 20);

        governor.Reconcile("ollama", [("other:latest", 30, null)]);

        var names = governor.Snapshot().Models.Select(m => m.Model).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        CollectionAssert.AreEqual(new[] { "new:latest", "other:latest" }, names);
        Assert.AreEqual(50, governor.Snapshot().CommittedBytes);
    }

    [TestMethod]
    public void Models_past_their_expiry_stop_counting()
    {
        var governor = new ResourceGovernor(100);
        governor.Reconcile("ollama", [("expired:latest", 90, DateTimeOffset.UtcNow.AddSeconds(-1))]);

        governor.Admit("llamacpp", "a.gguf", 90);

        Assert.AreEqual(90, governor.Snapshot().CommittedBytes);
    }

    [TestMethod]
    public void Without_a_limit_nothing_is_refused_but_the_sum_is_still_kept()
    {
        var governor = new ResourceGovernor(null);
        governor.Admit("a", "m1", long.MaxValue / 4).Complete(long.MaxValue / 4, null);
        governor.Admit("b", "m2", long.MaxValue / 4);

        Assert.IsNull(governor.Snapshot().LimitBytes);
        Assert.AreEqual(2, governor.Snapshot().Models.Count);
    }

    [TestMethod]
    public void A_limit_must_be_positive()
    {
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new ResourceGovernor(0));
    }

    [TestMethod]
    public void Downloads_on_one_volume_share_its_free_space()
    {
        var governor = new ResourceGovernor(null);
        var storage = new StorageInfo("/tnagy-test/models", TotalBytes: 4096 * MiB, FreeBytes: 1024 * MiB);

        using var first = governor.Reserve(storage, 600 * MiB);

        // 424 MiB are left after the first reservation; 600 MiB plus the 256 MiB margin do not fit.
        Assert.ThrowsExactly<InsufficientDiskSpaceException>(() => governor.Reserve(storage, 600 * MiB));
    }

    [TestMethod]
    public void Disposing_a_download_returns_its_space_and_updating_it_keeps_the_sum_current()
    {
        var governor = new ResourceGovernor(null);
        var storage = new StorageInfo("/tnagy-test/models", TotalBytes: 4096 * MiB, FreeBytes: 1024 * MiB);
        var first = governor.Reserve(storage, 600 * MiB);

        first.Update(storage with { FreeBytes = 900 * MiB }, 100 * MiB);
        using var second = governor.Reserve(storage, 500 * MiB);

        first.Dispose();
        Assert.ThrowsExactly<InsufficientDiskSpaceException>(() => governor.Reserve(storage with { FreeBytes = 600 * MiB }, 400 * MiB));
        second.Dispose();
    }
}

[TestClass]
public class ResourceLimitRuntimeTests
{
    [TestMethod]
    public async Task Runtime_refuses_an_ollama_load_that_would_exceed_the_shared_limit()
    {
        var loaded = new HashSet<string>(StringComparer.Ordinal);
        var handler = FakeHandler.OllamaWith(r => r.RequestUri!.AbsolutePath switch
        {
            "/api/tags" => FakeHandler.Json("""{"models":[{"name":"a:latest","size":60},{"name":"b:latest","size":60}]}"""),
            "/api/ps" => FakeHandler.Json(
                "{\"models\":[" + string.Join(",", loaded.Select(name => $"{{\"name\":\"{name}\",\"size\":60,\"size_vram\":0}}")) + "]}"),
            "/api/generate" => Generate(r, loaded),
            _ => null,
        });
        var provider = new OllamaProvider(new OllamaOptions { AutoStartServer = false }, httpClient: new HttpClient(handler));
        using var runtime = new LocalAIRuntime([provider], limits: new ResourceLimits { MaxModelMemoryBytes = 100 });
        var lifecycle = runtime.GetLifecycle("ollama");

        await lifecycle.LoadModelAsync("a");
        var error = await Assert2.ThrowsAsync<InsufficientModelMemoryException>(() => lifecycle.LoadModelAsync("b"));

        Assert.AreEqual(60, error.RequiredBytes);
        Assert.AreEqual(40, error.AvailableBytes);
        Assert.IsFalse(handler.Bodies.Any(body => body.Contains("\"model\":\"b\"", StringComparison.Ordinal)), "b must not be sent to Ollama.");

        var usage = await runtime.GetModelMemoryUsageAsync();
        Assert.AreEqual(60, usage.CommittedBytes);
        Assert.AreEqual(100, usage.LimitBytes);
        Assert.AreEqual("a:latest", usage.Models.Single().Model);

        await lifecycle.UnloadModelAsync("a");
        Assert.AreEqual(0, (await runtime.GetModelMemoryUsageAsync()).CommittedBytes);

        await lifecycle.LoadModelAsync("b");
        Assert.AreEqual(60, (await runtime.GetModelMemoryUsageAsync()).CommittedBytes);
    }

    [TestMethod]
    public async Task Runtime_counts_an_ollama_model_that_ollama_unloaded_by_itself_as_released()
    {
        var loaded = new HashSet<string>(StringComparer.Ordinal);
        var handler = FakeHandler.OllamaWith(r => r.RequestUri!.AbsolutePath switch
        {
            "/api/tags" => FakeHandler.Json("""{"models":[{"name":"a:latest","size":60}]}"""),
            "/api/ps" => FakeHandler.Json(
                "{\"models\":[" + string.Join(",", loaded.Select(name => $"{{\"name\":\"{name}\",\"size\":60,\"size_vram\":0}}")) + "]}"),
            "/api/generate" => Generate(r, loaded),
            _ => null,
        });
        var provider = new OllamaProvider(new OllamaOptions { AutoStartServer = false }, httpClient: new HttpClient(handler));
        using var runtime = new LocalAIRuntime([provider], limits: new ResourceLimits { MaxModelMemoryBytes = 100 });
        await runtime.GetLifecycle("ollama").LoadModelAsync("a");

        // Ollama expires the model on its own: it is no longer in /api/ps.
        loaded.Clear();

        Assert.AreEqual(0, (await runtime.GetModelMemoryUsageAsync()).CommittedBytes);
    }

    [TestMethod]
    public async Task Runtime_refuses_a_llama_cpp_model_that_does_not_fit_before_starting_a_server()
    {
        using var dir = new TempDirectory();
        File.WriteAllBytes(dir.File("big.gguf"), new byte[60]);
        File.WriteAllText(dir.File("llama-server"), "not a real server");
        var provider = new LlamaCppProvider(new LlamaCppOptions { ModelsDirectory = dir.Path, ExecutablePath = dir.File("llama-server"), AutoStartServer = false });
        using var runtime = new LocalAIRuntime([provider], limits: new ResourceLimits { MaxModelMemoryBytes = 50 });

        var error = await Assert2.ThrowsAsync<InsufficientModelMemoryException>(() => runtime.GetLifecycle("llamacpp").LoadModelAsync("big.gguf"));

        Assert.AreEqual(60, error.RequiredBytes);
        Assert.AreEqual(0, (await runtime.GetModelMemoryUsageAsync()).Models.Count);
    }

    [TestMethod]
    public async Task A_llama_cpp_load_that_fails_to_start_releases_its_share_of_the_limit()
    {
        using var dir = new TempDirectory();
        File.WriteAllBytes(dir.File("a.gguf"), new byte[60]);
        File.WriteAllBytes(dir.File("b.gguf"), new byte[60]);
        File.WriteAllText(dir.File("llama-server"), "not a real server");
        var provider = new LlamaCppProvider(new LlamaCppOptions { ModelsDirectory = dir.Path, ExecutablePath = dir.File("llama-server"), AutoStartServer = false });
        using var runtime = new LocalAIRuntime([provider], limits: new ResourceLimits { MaxModelMemoryBytes = 100 });

        // The file is not an executable, so the server cannot start. Its 60 bytes must not stay charged.
        await Assert2.ThrowsAsync<ProviderUnavailableException>(() => runtime.GetLifecycle("llamacpp").LoadModelAsync("a.gguf"));

        Assert.AreEqual(0, (await runtime.GetModelMemoryUsageAsync()).CommittedBytes);
        await Assert2.ThrowsAsync<ProviderUnavailableException>(() => runtime.GetLifecycle("llamacpp").LoadModelAsync("b.gguf"));
    }

    /// <summary>Loads a model on a generate request without a prompt, and unloads it when keep_alive is "0".</summary>
    private static HttpResponseMessage Generate(HttpRequestMessage request, HashSet<string> loaded)
    {
        var body = JsonDocument.Parse(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult()).RootElement;
        var name = body.GetProperty("model").GetString()!;
        var key = name.Contains(':', StringComparison.Ordinal) ? name : name + ":latest";
        if (body.TryGetProperty("keep_alive", out var keepAlive) && keepAlive.GetString() == "0")
        {
            loaded.Remove(key);
        }
        else
        {
            loaded.Add(key);
        }

        return FakeHandler.Json("""{"model":"x","done":true}""");
    }
}
