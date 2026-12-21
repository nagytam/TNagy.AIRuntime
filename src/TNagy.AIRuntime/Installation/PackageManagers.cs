namespace TNagy.AIRuntime;

/// <summary>A local package manager that can install software by package id.</summary>
public interface IPackageManager
{
    /// <summary>Short name used as a key, for example "winget" or "brew".</summary>
    string Name { get; }

    /// <summary>True when this package manager exists on the current operating system.</summary>
    bool IsSupportedOnCurrentPlatform { get; }

    /// <summary>True when the package manager executable can be found.</summary>
    Task<bool> IsAvailableAsync(CancellationToken cancellationToken = default);

    /// <summary>Installs a package by its id for this package manager.</summary>
    Task<ProcessResult> InstallAsync(string packageId, CancellationToken cancellationToken = default);
}

/// <summary>Base for package managers that are driven by a command line tool.</summary>
public abstract class CommandPackageManager : IPackageManager
{
    private readonly IProcessRunner _runner;

    protected CommandPackageManager(IProcessRunner? runner = null)
    {
        _runner = runner ?? new SystemProcessRunner();
    }

    public abstract string Name { get; }

    public abstract bool IsSupportedOnCurrentPlatform { get; }

    /// <summary>The command name, looked up on PATH first.</summary>
    protected abstract string Executable { get; }

    /// <summary>Well-known locations checked when the command is not on PATH.</summary>
    protected abstract IEnumerable<string> KnownLocations { get; }

    protected abstract IReadOnlyList<string> BuildInstallArguments(string packageId);

    public Task<bool> IsAvailableAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(IsSupportedOnCurrentPlatform && ResolveExecutable() is not null);

    public Task<ProcessResult> InstallAsync(string packageId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageId);
        if (!IsSupportedOnCurrentPlatform)
        {
            throw new PlatformNotSupportedException($"{Name} is not available on {PlatformInfo.OperatingSystemName}.");
        }

        var executable = ResolveExecutable()
            ?? throw new LocalAIException($"{Name} was not found on this machine.");

        return _runner.RunAsync(executable, BuildInstallArguments(packageId), cancellationToken);
    }

    private string? ResolveExecutable() =>
        ExecutableLocator.FindOnPath(Executable) ?? ExecutableLocator.FindFirst(KnownLocations);
}

/// <summary>Windows Package Manager (winget).</summary>
public sealed class WinGetPackageManager : CommandPackageManager
{
    public const string ManagerName = "winget";

    public WinGetPackageManager(IProcessRunner? runner = null) : base(runner) { }

    public override string Name => ManagerName;

    public override bool IsSupportedOnCurrentPlatform => PlatformInfo.IsWindows;

    protected override string Executable => "winget";

    protected override IEnumerable<string> KnownLocations => new[]
    {
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "winget.exe"),
    };

    protected override IReadOnlyList<string> BuildInstallArguments(string packageId) =>
    [
        "install", "--id", packageId, "--exact", "--source", "winget",
        "--silent", "--accept-package-agreements", "--accept-source-agreements", "--disable-interactivity",
    ];
}

/// <summary>Homebrew, used on macOS and on Linux.</summary>
public sealed class HomebrewPackageManager : CommandPackageManager
{
    public const string ManagerName = "brew";

    public HomebrewPackageManager(IProcessRunner? runner = null) : base(runner) { }

    public override string Name => ManagerName;

    public override bool IsSupportedOnCurrentPlatform => PlatformInfo.IsMacOS || PlatformInfo.IsLinux;

    protected override string Executable => "brew";

    protected override IEnumerable<string> KnownLocations => new[]
    {
        "/opt/homebrew/bin/brew",
        "/usr/local/bin/brew",
        "/home/linuxbrew/.linuxbrew/bin/brew",
    };

    protected override IReadOnlyList<string> BuildInstallArguments(string packageId) =>
        ["install", packageId];
}

public static class DefaultPackageManagers
{
    /// <summary>Package managers in preference order. Unsupported ones are filtered out by the installer.</summary>
    public static IReadOnlyList<IPackageManager> Create(IProcessRunner? runner = null) =>
        [new WinGetPackageManager(runner), new HomebrewPackageManager(runner)];
}
