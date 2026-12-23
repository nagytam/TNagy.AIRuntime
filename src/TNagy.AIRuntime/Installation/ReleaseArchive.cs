using System.Formats.Tar;
using System.IO.Compression;
using TNagy.AIRuntime.Internal;
using ZstdSharp;

namespace TNagy.AIRuntime.Installation;

/// <summary>
/// Unpacks the archives of a GitHub release: zip, tar.gz (<c>.tgz</c>) and tar.zst. Every entry must land inside the destination;
/// an entry that would not (the "zip slip") is skipped. A symbolic link is kept only when its target stays inside as well, because
/// the program's GPU libraries are linked that way.
/// </summary>
internal static class ReleaseArchive
{
    internal static void Extract(string package, string destination)
    {
        Directory.CreateDirectory(destination);

        if (package.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            ExtractZip(package, destination);
            return;
        }

        using Stream file = File.OpenRead(package);
        using Stream archive = package.EndsWith(".tar.zst", StringComparison.OrdinalIgnoreCase)
            ? new DecompressionStream(file)
            : new GZipStream(file, CompressionMode.Decompress);
        ExtractTar(archive, destination);
    }

    /// <summary>The full path of an archive entry inside <paramref name="destination"/>; null when it would land outside.</summary>
    internal static string? Inside(string destination, string entryName)
    {
        if (string.IsNullOrEmpty(entryName) || Path.IsPathRooted(entryName))
        {
            return null;
        }

        var root = PathSafety.WithTrailingSeparator(destination);
        var target = Path.GetFullPath(Path.Combine(root, entryName.Replace('/', Path.DirectorySeparatorChar)));
        return target.StartsWith(root, StringComparison.Ordinal) ? target : null;
    }

    /// <summary>Whether a symbolic link's resolved target stays inside the destination.</summary>
    private static bool IsInsideDestination(string destination, string linkTarget)
    {
        var root = PathSafety.WithTrailingSeparator(destination);
        return Path.GetFullPath(linkTarget).StartsWith(root, StringComparison.Ordinal);
    }

    private static void ExtractZip(string package, string destination)
    {
        using var archive = ZipFile.OpenRead(package);
        foreach (var entry in archive.Entries)
        {
            var target = Inside(destination, entry.FullName);
            if (target is null)
            {
                continue;
            }

            if (entry.FullName.EndsWith('/'))
            {
                Directory.CreateDirectory(target);
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            entry.ExtractToFile(target, overwrite: true);
        }
    }

    private static void ExtractTar(Stream archive, string destination)
    {
        using var tar = new TarReader(archive);
        while (tar.GetNextEntry() is { } entry)
        {
            var target = Inside(destination, entry.Name);
            if (target is null)
            {
                continue;
            }

            switch (entry.EntryType)
            {
                case TarEntryType.Directory:
                    Directory.CreateDirectory(target);
                    break;

                case TarEntryType.RegularFile:
                case TarEntryType.V7RegularFile:
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    entry.ExtractToFile(target, overwrite: true);
                    if (!OperatingSystem.IsWindows())
                    {
                        File.SetUnixFileMode(target, entry.Mode);
                    }

                    break;

                case TarEntryType.SymbolicLink:
                    if (!OperatingSystem.IsWindows() && entry.LinkName is { Length: > 0 } link
                        && IsInsideDestination(destination, Path.Combine(Path.GetDirectoryName(target)!, link)))
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                        File.CreateSymbolicLink(target, link);
                    }

                    break;

                default:
                    // Hard links, devices and other entry kinds are not part of a release.
                    break;
            }
        }
    }
}
