namespace TNagy.AIRuntime.Internal;

/// <summary>Disk space checks for model storage.</summary>
internal static class DiskSpace
{
    /// <summary>Space kept free after a download, so the system does not run out right after it.</summary>
    public const long SafetyMarginBytes = 256L * 1024 * 1024;

    /// <summary>Reports the volume that holds <paramref name="path"/>. A missing directory is measured through its nearest existing parent.</summary>
    public static StorageInfo Query(string path)
    {
        var full = Path.GetFullPath(path);
        var drive = FindDrive(full)
            ?? throw new LocalAIException($"Could not find the volume that holds '{full}'.");

        return new StorageInfo(full, drive.TotalSize, drive.AvailableFreeSpace);
    }

    /// <summary>Root of the volume that holds <paramref name="path"/>. Two paths with the same root share free space.</summary>
    public static string VolumeOf(string path)
    {
        var full = Path.GetFullPath(path);
        return FindDrive(full)?.RootDirectory.FullName ?? Path.GetPathRoot(full) ?? full;
    }

    private static DriveInfo? FindDrive(string full)
    {
        var probe = full;
        while (!Directory.Exists(probe) && Path.GetDirectoryName(probe) is { Length: > 0 } parent && parent != probe)
        {
            probe = parent;
        }

        return DriveInfo.GetDrives()
            .Where(d => d.IsReady && probe.StartsWith(d.RootDirectory.FullName, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(d => d.RootDirectory.FullName.Length)
            .FirstOrDefault();
    }

    /// <summary>Sums the model files under a directory. Unfinished downloads (.part, -partial) are counted separately.</summary>
    public static (long ModelBytes, long PartialBytes) MeasureDirectory(string path)
    {
        if (!Directory.Exists(path))
        {
            return (0, 0);
        }

        long models = 0, partial = 0;
        foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
        {
            try
            {
                var length = new FileInfo(file).Length;
                if (file.EndsWith(".part", StringComparison.OrdinalIgnoreCase) || file.Contains("-partial", StringComparison.OrdinalIgnoreCase))
                {
                    partial += length;
                }
                else
                {
                    models += length;
                }
            }
            catch (IOException)
            {
                // The file was removed while measuring.
            }
        }

        return (models, partial);
    }

    /// <summary>Throws when <paramref name="requiredBytes"/> plus the safety margin does not fit on the volume of <paramref name="storage"/>.</summary>
    public static void Require(StorageInfo storage, long requiredBytes)
    {
        if (requiredBytes > 0 && storage.FreeBytes < requiredBytes + SafetyMarginBytes)
        {
            throw new InsufficientDiskSpaceException(storage.Path, requiredBytes + SafetyMarginBytes, storage.FreeBytes);
        }
    }
}
