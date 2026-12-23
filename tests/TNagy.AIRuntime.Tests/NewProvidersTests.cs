using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using TNagy.AIRuntime.DockerModelRunner;
using TNagy.AIRuntime.Llamafile;
using TNagy.AIRuntime.MlxLm;

namespace TNagy.AIRuntime.Tests;

[TestClass]
public class DockerModelRunnerProviderTests
{
    [TestMethod]
    public async Task Pull_runs_docker_model_pull_and_reports_success()
    {
        using var docker = new TempDirectory();
        var dockerPath = docker.File("docker");
        File.WriteAllText(dockerPath, "");
        var runner = new Mock<IProcessRunner>();
        runner.Setup(r => r.RunAsync(dockerPath, It.Is<IReadOnlyList<string>>(a => a.SequenceEqual(new[] { "model", "pull", "ai/smollm2" })), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProcessResult(0, "", ""));

        var provider = new DockerModelRunnerProvider(new DockerModelRunnerOptions { ExecutablePath = dockerPath }, runner.Object);

        var progress = new List<PullProgress>();
        await foreach (var p in provider.PullModelAsync("ai/smollm2"))
        {
            progress.Add(p);
        }

        Assert.IsTrue(progress.Last().IsComplete);
        runner.VerifyAll();
    }

    [TestMethod]
    public async Task Pull_throws_with_docker_output_when_the_command_fails()
    {
        using var docker = new TempDirectory();
        var dockerPath = docker.File("docker");
        File.WriteAllText(dockerPath, "");
        var runner = new Mock<IProcessRunner>();
        runner.Setup(r => r.RunAsync(It.IsAny<string>(), It.IsAny<IReadOnlyList<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProcessResult(1, "", "no such model"));

        var provider = new DockerModelRunnerProvider(new DockerModelRunnerOptions { ExecutablePath = dockerPath }, runner.Object);

        var ex = await Assert.ThrowsExceptionAsync<LocalAIException>(async () =>
        {
            await foreach (var _ in provider.PullModelAsync("ai/missing")) { }
        });
        StringAssert.Contains(ex.Message, "no such model");
    }

    [TestMethod]
    public async Task Start_waits_until_the_runner_answers()
    {
        using var docker = new TempDirectory();
        var dockerPath = docker.File("docker");
        File.WriteAllText(dockerPath, "");
        var runner = new Mock<IProcessRunner>();
        runner.Setup(r => r.RunAsync(dockerPath, It.Is<IReadOnlyList<string>>(a => a.SequenceEqual(new[] { "model", "start-runner" })), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProcessResult(0, "", ""));
        var answersFrom = 3;
        var calls = 0;
        var handler = new FakeHandler(_ => ++calls < answersFrom
            ? throw new HttpRequestException("connection refused")
            : FakeHandler.Json("""{"data":[]}"""));
        var provider = new DockerModelRunnerProvider(
            new DockerModelRunnerOptions { ExecutablePath = dockerPath, StartupTimeout = TimeSpan.FromSeconds(10) },
            runner.Object,
            new HttpClient(handler));

        await provider.StartAsync();

        runner.VerifyAll();
        Assert.IsTrue(calls >= answersFrom);
    }

    [TestMethod]
    public async Task Start_fails_when_the_runner_does_not_answer_within_the_startup_timeout()
    {
        using var docker = new TempDirectory();
        var dockerPath = docker.File("docker");
        File.WriteAllText(dockerPath, "");
        var runner = new Mock<IProcessRunner>();
        runner.Setup(r => r.RunAsync(It.IsAny<string>(), It.IsAny<IReadOnlyList<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProcessResult(0, "", ""));
        var provider = new DockerModelRunnerProvider(
            new DockerModelRunnerOptions { ExecutablePath = dockerPath, StartupTimeout = TimeSpan.FromMilliseconds(400) },
            runner.Object,
            new HttpClient(FakeHandler.Down()));

        await Assert.ThrowsExceptionAsync<ProviderUnavailableException>(() => provider.StartAsync());
    }

    [TestMethod]
    public async Task Status_is_not_installed_without_docker()
    {
        var provider = new DockerModelRunnerProvider(
            new DockerModelRunnerOptions { ExecutablePath = Path.Combine(Path.GetTempPath(), "no-such-docker") },
            Mock.Of<IProcessRunner>());

        var status = await provider.GetStatusAsync();

        Assert.IsFalse(status.IsInstalled);
        Assert.AreEqual("docker-model-runner", status.ProviderId);
    }

    [TestMethod]
    public async Task Install_explains_how_to_set_up_docker_when_docker_is_missing()
    {
        var provider = new DockerModelRunnerProvider(
            new DockerModelRunnerOptions { ExecutablePath = Path.Combine(Path.GetTempPath(), "no-such-docker") },
            Mock.Of<IProcessRunner>());

        var result = await provider.InstallAsync();

        Assert.IsFalse(result.Succeeded);
        StringAssert.Contains(result.Message, "Model Runner");
    }
}

[TestClass]
public class MlxLmProviderTests
{
    [TestMethod]
    [DataRow("models--mlx-community--Llama-3.2-3B-Instruct-4bit", "mlx-community/Llama-3.2-3B-Instruct-4bit")]
    [DataRow("models--org--name", "org/name")]
    public void RepositoryOf_maps_hub_folder_to_repository(string folder, string expected)
    {
        Assert.AreEqual(expected, MlxLmProvider.RepositoryOf(folder));
    }

    [TestMethod]
    public void ListModels_returns_only_downloaded_repositories()
    {
        using var hub = new TempDirectory();
        Directory.CreateDirectory(Path.Combine(hub.Path, "models--mlx-community--Done", "snapshots", "abc"));
        File.WriteAllText(Path.Combine(hub.Path, "models--mlx-community--Done", "snapshots", "abc", "config.json"), "{}");
        Directory.CreateDirectory(Path.Combine(hub.Path, "models--mlx-community--Empty", "snapshots"));

        var provider = new MlxLmProvider(new MlxLmOptions { HuggingFaceHubDirectory = hub.Path });

        var models = provider.ListModelsAsync().GetAwaiter().GetResult();

        Assert.AreEqual(1, models.Count);
        Assert.AreEqual("mlx-community/Done", models[0].Name);
    }

    [TestMethod]
    public async Task Pull_rejects_names_that_are_not_repositories()
    {
        var provider = new MlxLmProvider(new MlxLmOptions());

        await Assert.ThrowsExceptionAsync<LocalAIException>(async () =>
        {
            await foreach (var _ in provider.PullModelAsync("not a repository")) { }
        });
    }

    [TestMethod]
    public async Task Install_refuses_outside_macos_on_apple_silicon()
    {
        if (MlxLmProvider.IsSupportedOnThisMachine)
        {
            Assert.Inconclusive("Runs only on Apple silicon machines to check the refusal.");
        }

        var provider = new MlxLmProvider(new MlxLmOptions(), Mock.Of<IProcessRunner>());

        var result = await provider.InstallAsync();

        Assert.IsFalse(result.Succeeded);
        StringAssert.Contains(result.Message, "Apple silicon");
    }

    [TestMethod]
    public void Embeddings_are_not_served()
    {
        var provider = new MlxLmProvider(new MlxLmOptions());

        Assert.ThrowsException<LocalAIException>(() => provider.CreateEmbeddingGenerator("mlx-community/x"));
    }
}

[TestClass]
public class LlamafileProviderTests
{
    [TestMethod]
    public void Default_download_url_is_built_from_the_pinned_version()
    {
        var url = LlamafileProvider.DefaultDownloadUrl("0.10.1");

        StringAssert.Contains(url.ToString(), "/releases/download/0.10.1/llamafile-0.10.1");
        Assert.AreEqual("https", url.Scheme);
    }

    [TestMethod]
    public async Task Install_uses_an_executable_that_is_already_configured()
    {
        using var dir = new TempDirectory();
        var executable = dir.File("llamafile");
        File.WriteAllText(executable, "");

        var provider = new LlamafileProvider(new LlamafileOptions { ExecutablePath = executable, ModelsDirectory = dir.Path });

        var result = await provider.InstallAsync();
        var status = await provider.GetStatusAsync();

        Assert.IsTrue(result.Succeeded);
        Assert.AreEqual(executable, result.ExecutablePath);
        Assert.IsTrue(status.IsInstalled);
    }

    [TestMethod]
    public void Chat_client_is_refused_until_llamafile_is_installed()
    {
        using var dir = new TempDirectory();
        var provider = new LlamafileProvider(new LlamafileOptions
        {
            ExecutablePath = dir.File("missing-llamafile"),
            BinaryDirectory = dir.Path,
            ModelsDirectory = dir.Path,
        });

        // Without this check the llama.cpp provider would start llama-server from PATH instead.
        Assert.ThrowsException<ProviderNotInstalledException>(() => provider.CreateChatClient("model.gguf"));
    }

    [TestMethod]
    public void Install_refuses_a_non_https_download()
    {
        using var dir = new TempDirectory();
        var provider = new LlamafileProvider(new LlamafileOptions
        {
            BinaryDirectory = dir.Path,
            DownloadUrl = new Uri("http://example.invalid/llamafile"),
        });

        var result = provider.InstallAsync().GetAwaiter().GetResult();

        Assert.IsFalse(result.Succeeded);
        StringAssert.Contains(result.Message, "https");
    }
}
