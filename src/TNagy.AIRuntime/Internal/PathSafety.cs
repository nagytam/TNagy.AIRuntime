namespace TNagy.AIRuntime.Internal;

/// <summary>Path checks that hold whether or not the directory is given with a trailing separator.</summary>
internal static class PathSafety
{
    /// <summary>The full path of <paramref name="directory"/> ending in one separator (a root keeps its own separator only).</summary>
    public static string WithTrailingSeparator(string directory)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        return full.EndsWith(Path.DirectorySeparatorChar) || full.EndsWith(Path.AltDirectorySeparatorChar)
            ? full
            : full + Path.DirectorySeparatorChar;
    }

    /// <summary>Whether <paramref name="path"/> is strictly inside <paramref name="directory"/> (not the directory itself).</summary>
    public static bool IsInside(string directory, string path, StringComparison comparison) =>
        Path.GetFullPath(path).StartsWith(WithTrailingSeparator(directory), comparison);

    /// <summary>The comparison that matches the file system of the current platform: case-insensitive on Windows only.</summary>
    public static StringComparison PathComparison => PlatformInfo.IsWindows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
}
