namespace IqTester;

/// <summary>
/// The model cache: the folder the downloaded models are kept in, and the most bytes it may hold. The bytes in use are the sizes
/// of the files under the folder's blobs directory (model layers and partial downloads), measured at most once a second.
/// </summary>
public sealed class CacheGuard(string directory, long maxBytes)
{
    private static readonly TimeSpan Refresh = TimeSpan.FromSeconds(1);
    private readonly object _gate = new();
    private long _used;
    private DateTime _measuredAt = DateTime.MinValue;

    public string Directory { get; } = directory;

    public long MaxBytes { get; } = maxBytes;

    /// <summary>The bytes the cache holds now.</summary>
    public long Used()
    {
        lock (_gate)
        {
            if (DateTime.UtcNow - _measuredAt < Refresh)
            {
                return _used;
            }

            _used = Measure();
            _measuredAt = DateTime.UtcNow;
            return _used;
        }
    }

    /// <summary>True when the cache holds its maximum or more.</summary>
    public bool Full => Used() >= MaxBytes;

    private long Measure()
    {
        var blobs = Path.Combine(Directory, "blobs");
        if (!System.IO.Directory.Exists(blobs))
        {
            return 0;
        }

        long total = 0;
        foreach (var file in new DirectoryInfo(blobs).EnumerateFiles("*", SearchOption.AllDirectories))
        {
            try
            {
                total += file.Length;
            }
            catch (IOException)
            {
                // A file removed while it is measured counts as nothing.
            }
        }

        return total;
    }
}
