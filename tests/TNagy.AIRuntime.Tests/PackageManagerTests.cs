using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;

namespace TNagy.AIRuntime.Tests;

[TestClass]
public class DefaultPackageManagersTests
{
    [TestMethod]
    public void Create_returns_winget_apt_then_homebrew()
    {
        var managers = DefaultPackageManagers.Create(Mock.Of<IProcessRunner>());

        CollectionAssert.AreEqual(new[] { "winget", "apt", "brew" }, managers.Select(m => m.Name).ToArray());
    }

    [TestMethod]
    public void Each_default_manager_is_supported_on_exactly_its_platforms()
    {
        var managers = DefaultPackageManagers.Create(Mock.Of<IProcessRunner>()).ToDictionary(m => m.Name);

        Assert.AreEqual(PlatformInfo.IsWindows, managers["winget"].IsSupportedOnCurrentPlatform);
        Assert.AreEqual(PlatformInfo.IsMacOS || PlatformInfo.IsLinux, managers["brew"].IsSupportedOnCurrentPlatform);
    }
}

[TestClass]
public class CommandPackageManagerTests
{
    [TestMethod]
    public async Task IsAvailable_is_false_when_executable_is_missing()
    {
        using var path = new PathScope("/tnagy-empty-path");
        var manager = new HomebrewPackageManager(Mock.Of<IProcessRunner>());

        if (manager.IsSupportedOnCurrentPlatform && !File.Exists("/opt/homebrew/bin/brew")
            && !File.Exists("/usr/local/bin/brew") && !File.Exists("/home/linuxbrew/.linuxbrew/bin/brew"))
        {
            Assert.IsFalse(await manager.IsAvailableAsync());
        }
    }

    [TestMethod]
    public async Task IsAvailable_is_false_on_unsupported_platform()
    {
        var manager = new WinGetPackageManager(Mock.Of<IProcessRunner>());

        if (!manager.IsSupportedOnCurrentPlatform)
        {
            Assert.IsFalse(await manager.IsAvailableAsync());
        }
    }

    [TestMethod]
    public async Task InstallAsync_throws_on_unsupported_platform()
    {
        var manager = new WinGetPackageManager(Mock.Of<IProcessRunner>());
        if (manager.IsSupportedOnCurrentPlatform)
        {
            Assert.Inconclusive("winget is supported here.");
        }

        await Assert.ThrowsExactlyAsync<PlatformNotSupportedException>(() => manager.InstallAsync("Ollama.Ollama"));
    }

    [TestMethod]
    public async Task InstallAsync_throws_when_executable_cannot_be_found()
    {
        using var path = new PathScope("/tnagy-empty-path");
        var manager = new HomebrewPackageManager(Mock.Of<IProcessRunner>());
        if (!manager.IsSupportedOnCurrentPlatform)
        {
            Assert.Inconclusive("brew is not supported here.");
        }
        if (await manager.IsAvailableAsync())
        {
            Assert.Inconclusive("brew is installed on this machine.");
        }

        await Assert.ThrowsAsync<LocalAIException>(() => manager.InstallAsync("ollama"));
    }

    [TestMethod]
    public async Task Homebrew_runs_brew_install_with_package_id()
    {
        if (!PlatformInfo.IsMacOS && !PlatformInfo.IsLinux)
        {
            Assert.Inconclusive("Homebrew is not supported here.");
        }

        using var dir = new TempDirectory();
        var brew = dir.File("brew");
        File.WriteAllText(brew, "#!/bin/sh\n");
        using var path = new PathScope(dir.Path);

        var runner = new Mock<IProcessRunner>();
        runner.Setup(r => r.RunAsync(brew, It.IsAny<IReadOnlyList<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProcessResult(0, "installed", ""));

        var result = await new HomebrewPackageManager(runner.Object).InstallAsync("ollama");

        Assert.IsTrue(result.Succeeded);
        runner.Verify(r => r.RunAsync(brew, It.Is<IReadOnlyList<string>>(a => a.SequenceEqual(new[] { "install", "ollama" })), It.IsAny<CancellationToken>()), Times.Once);
    }

    [TestMethod]
    public async Task WinGet_runs_silent_exact_install_with_package_id()
    {
        if (!PlatformInfo.IsWindows)
        {
            Assert.Inconclusive("winget is not supported here.");
        }

        using var dir = new TempDirectory();
        var winget = dir.File("winget.exe");
        File.WriteAllText(winget, "x");
        using var path = new PathScope(dir.Path);

        var runner = new Mock<IProcessRunner>();
        runner.Setup(r => r.RunAsync(It.IsAny<string>(), It.IsAny<IReadOnlyList<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProcessResult(0, "", ""));

        await new WinGetPackageManager(runner.Object).InstallAsync("Ollama.Ollama");

        // The resolved path may differ in extension casing from the file we created (PATHEXT), so match case-insensitively.
        runner.Verify(r => r.RunAsync(It.Is<string>(p => string.Equals(p, winget, StringComparison.OrdinalIgnoreCase)), It.Is<IReadOnlyList<string>>(a =>
            a.Contains("install") && a.Contains("Ollama.Ollama") && a.Contains("--exact") && a.Contains("--silent")),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [TestMethod]
    public void Names_are_stable_keys_for_package_ids()
    {
        Assert.AreEqual("winget", WinGetPackageManager.ManagerName);
        Assert.AreEqual("brew", HomebrewPackageManager.ManagerName);
    }
}

[TestClass]
public class PackageManagerMockTests
{
    [TestMethod]
    public void Mocked_package_manager_can_be_used_through_interface()
    {
        var manager = new Mock<IPackageManager>();
        manager.SetupGet(m => m.Name).Returns("fake");
        manager.SetupGet(m => m.IsSupportedOnCurrentPlatform).Returns(true);

        Assert.AreEqual("fake", manager.Object.Name);
        Assert.IsTrue(manager.Object.IsSupportedOnCurrentPlatform);
    }
}
