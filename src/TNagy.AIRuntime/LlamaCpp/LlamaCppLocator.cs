namespace TNagy.AIRuntime.LlamaCpp;

/// <summary>Finds the llama-server executable on Linux, Windows and macOS.</summary>
internal static class LlamaCppLocator
{
    public const string ExecutableName = "llama-server";

    public static string? Find(LlamaCppOptions options)
    {
        if (!string.IsNullOrWhiteSpace(options.ExecutablePath))
        {
            return File.Exists(options.ExecutablePath) ? Path.GetFullPath(options.ExecutablePath) : null;
        }

        return ExecutableLocator.FindOnPath(ExecutableName) ?? ExecutableLocator.FindFirst(KnownLocations());
    }

    public static IEnumerable<string> KnownLocations()
    {
        if (PlatformInfo.IsWindows)
        {
            yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WinGet", "Links", ExecutableName + ".exe");
            yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "llama.cpp", ExecutableName + ".exe");
        }
        else if (PlatformInfo.IsMacOS)
        {
            yield return "/opt/homebrew/bin/" + ExecutableName;
            yield return "/usr/local/bin/" + ExecutableName;
        }
        else
        {
            yield return "/usr/local/bin/" + ExecutableName;
            yield return "/usr/bin/" + ExecutableName;
            yield return "/home/linuxbrew/.linuxbrew/bin/" + ExecutableName;
        }
    }
}
