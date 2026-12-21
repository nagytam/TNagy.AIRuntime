namespace TNagy.AIRuntime.Internal;

/// <summary>Reads system memory. Linux reports what is available; other platforms report only the total that the runtime can use.</summary>
internal static class SystemMemory
{
    public static SystemMemoryInfo Query()
    {
        if (PlatformInfo.IsLinux && File.Exists("/proc/meminfo"))
        {
            long? total = null, available = null;
            foreach (var line in File.ReadLines("/proc/meminfo"))
            {
                var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 2 && long.TryParse(parts[1], out var kb))
                {
                    if (line.StartsWith("MemTotal:", StringComparison.Ordinal)) total = kb * 1024;
                    if (line.StartsWith("MemAvailable:", StringComparison.Ordinal)) available = kb * 1024;
                }
            }

            if (total is not null)
            {
                return new SystemMemoryInfo(total.Value, available);
            }
        }

        return new SystemMemoryInfo(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes, AvailableBytes: null);
    }
}
