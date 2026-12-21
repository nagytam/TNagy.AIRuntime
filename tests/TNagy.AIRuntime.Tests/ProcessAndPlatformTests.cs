using Microsoft.VisualStudio.TestTools.UnitTesting;
using TNagy.AIRuntime.Ollama;

namespace TNagy.AIRuntime.Tests;

[TestClass]
public class ExecutableLocatorTests
{
    [TestMethod]
    public void FindOnPath_returns_null_for_unknown_executable()
    {
        Assert.IsNull(ExecutableLocator.FindOnPath("tnagy-definitely-not-a-real-tool-" + Guid.NewGuid().ToString("N")));
    }

    [TestMethod]
    public void FindOnPath_finds_file_in_a_directory_on_path()
    {
        using var dir = new TempDirectory();
        var fileName = PlatformInfo.IsWindows ? "fake-tool.exe" : "fake-tool";
        File.WriteAllText(dir.File(fileName), "x");

        using var path = new PathScope("/tnagy-nonexistent-dir", dir.Path);

        // Windows returns the extension in PATHEXT casing (e.g. ".EXE"), so compare case-insensitively.
        var found = ExecutableLocator.FindOnPath("fake-tool");
        Assert.IsNotNull(found);
        Assert.AreEqual(dir.File(fileName).ToLowerInvariant(), found.ToLowerInvariant());
    }

    [TestMethod]
    public void FindOnPath_ignores_empty_path_entries()
    {
        using var dir = new TempDirectory();
        File.WriteAllText(dir.File(PlatformInfo.IsWindows ? "t.exe" : "t"), "x");

        using var path = new PathScope("", dir.Path);

        Assert.IsNotNull(ExecutableLocator.FindOnPath("t"));
    }

    [TestMethod]
    public void FindFirst_returns_first_existing_candidate()
    {
        using var dir = new TempDirectory();
        var existing = dir.File("here");
        File.WriteAllText(existing, "x");

        var found = ExecutableLocator.FindFirst(new[] { dir.File("missing"), existing, dir.File("also-missing") });

        Assert.AreEqual(existing, found);
    }

    [TestMethod]
    public void FindFirst_returns_null_when_nothing_exists()
    {
        Assert.IsNull(ExecutableLocator.FindFirst(new[] { "/tnagy/missing-a", "/tnagy/missing-b" }));
    }
}

[TestClass]
public class SystemProcessRunnerTests
{
    private static (string Program, string[] Args) Shell(string script) =>
        PlatformInfo.IsWindows
            ? ("cmd.exe", new[] { "/c", script })
            : ("/bin/sh", new[] { "-c", script });

    [TestMethod]
    public async Task RunAsync_captures_stdout_and_exit_code_zero()
    {
        var (program, args) = Shell(PlatformInfo.IsWindows ? "echo hello" : "echo hello");

        var result = await new SystemProcessRunner().RunAsync(program, args);

        Assert.AreEqual(0, result.ExitCode);
        Assert.IsTrue(result.Succeeded);
        StringAssert.Contains(result.StandardOutput, "hello");
    }

    [TestMethod]
    public async Task RunAsync_reports_nonzero_exit_code_and_stderr()
    {
        var (program, args) = Shell(PlatformInfo.IsWindows ? "echo boom 1>&2 & exit /b 3" : "echo boom 1>&2; exit 3");

        var result = await new SystemProcessRunner().RunAsync(program, args);

        Assert.AreEqual(3, result.ExitCode);
        Assert.IsFalse(result.Succeeded);
        StringAssert.Contains(result.StandardError, "boom");
    }

    [TestMethod]
    public async Task RunAsync_passes_arguments_without_shell_interpretation()
    {
        // "$HOME" must reach the program literally when passed as an argument (no shell expansion).
        if (PlatformInfo.IsWindows)
        {
            Assert.Inconclusive("Shell quoting differs on Windows.");
        }

        var result = await new SystemProcessRunner().RunAsync("/bin/echo", ["$HOME;literal"]);

        Assert.AreEqual("$HOME;literal", result.StandardOutput.Trim());
    }

    [TestMethod]
    public async Task RunAsync_honours_cancellation()
    {
        if (PlatformInfo.IsWindows)
        {
            Assert.Inconclusive("Uses sleep.");
        }

        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            new SystemProcessRunner().RunAsync("/bin/sleep", ["30"], cts.Token));
    }
}

[TestClass]
public class PlatformInfoTests
{
    [TestMethod]
    public void Exactly_one_os_flag_is_true()
    {
        var flags = new[] { PlatformInfo.IsWindows, PlatformInfo.IsMacOS, PlatformInfo.IsLinux }.Count(f => f);

        Assert.AreEqual(1, flags);
    }

    [TestMethod]
    public void OperatingSystemName_and_Architecture_are_populated()
    {
        Assert.IsFalse(string.IsNullOrWhiteSpace(PlatformInfo.OperatingSystemName));
        Assert.IsFalse(string.IsNullOrWhiteSpace(PlatformInfo.Architecture));
    }
}

[TestClass]
public class OllamaLocatorTests
{
    [TestMethod]
    public void Find_uses_explicit_path_when_it_exists()
    {
        using var dir = new TempDirectory();
        var exe = dir.File("ollama");
        File.WriteAllText(exe, "x");

        var found = OllamaLocator.Find(new OllamaOptions { ExecutablePath = exe });

        Assert.AreEqual(Path.GetFullPath(exe), found);
    }

    [TestMethod]
    public void Find_returns_null_when_explicit_path_is_missing()
    {
        // An explicit path never falls back to PATH, so this is null even if ollama is installed.
        var found = OllamaLocator.Find(new OllamaOptions { ExecutablePath = "/tnagy/missing/ollama" });

        Assert.IsNull(found);
    }

    [TestMethod]
    public void KnownLocations_are_not_empty_for_this_platform()
    {
        CollectionAssert.AreEqual(Array.Empty<string>(), OllamaLocator.KnownLocations().Where(string.IsNullOrEmpty).ToArray());
        Assert.IsTrue(OllamaLocator.KnownLocations().Any());
    }
}
