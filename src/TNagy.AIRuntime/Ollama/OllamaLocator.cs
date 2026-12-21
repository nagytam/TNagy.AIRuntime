namespace TNagy.AIRuntime.Ollama;

/// <summary>Finds the Ollama executable on Linux, Windows and macOS.</summary>
internal static class OllamaLocator
{
    public static string? Find(OllamaOptions options)
    {
        if (!string.IsNullOrWhiteSpace(options.ExecutablePath))
        {
            return File.Exists(options.ExecutablePath) ? Path.GetFullPath(options.ExecutablePath) : null;
        }

        if (options.Download?.BinaryPath is { } pinned)
        {
            return pinned;
        }

        return ExecutableLocator.FindOnPath("ollama") ?? ExecutableLocator.FindFirst(KnownLocations());
    }

    public static IEnumerable<string> KnownLocations()
    {
        if (PlatformInfo.IsWindows)
        {
            yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Ollama", "ollama.exe");
            yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Ollama", "ollama.exe");
        }
        else if (PlatformInfo.IsMacOS)
        {
            yield return "/Applications/Ollama.app/Contents/Resources/ollama";
            yield return "/opt/homebrew/bin/ollama";
            yield return "/usr/local/bin/ollama";
        }
        else
        {
            yield return "/usr/local/bin/ollama";
            yield return "/usr/bin/ollama";
            yield return "/home/linuxbrew/.linuxbrew/bin/ollama";
            yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin", "ollama");
        }
    }
}
