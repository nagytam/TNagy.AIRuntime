using System.Text.Json;

namespace IqTester;

/// <summary>
/// Keeps the model cache and Ollama's own store in step, with symbolic links instead of copies.
/// A model whose files are only in the cache is linked into the store, so Ollama sees it as installed and nothing is downloaded.
/// A model whose files are only in the store is copied into the cache, and the store file is then replaced by a link to the copy.
/// Ollama keeps each model as a manifest under <c>manifests/</c> and content-addressed blobs under <c>blobs/</c> (named sha256-&lt;hex&gt;).
/// </summary>
public static class ModelStore
{
    /// <summary>
    /// The store Ollama uses by default: OLLAMA_MODELS if set, else the snap install's models folder when it exists, else ~/.ollama/models.
    /// </summary>
    public static string DefaultStore
    {
        get
        {
            if (Environment.GetEnvironmentVariable("OLLAMA_MODELS") is { Length: > 0 } configured)
            {
                return configured;
            }

            const string snap = "/var/snap/ollama/common/models";
            return Directory.Exists(snap)
                ? snap
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ollama", "models");
        }
    }

    /// <summary>What a sync did: models linked from the cache, models moved into the cache, bytes copied, and problems found.</summary>
    public sealed record SyncResult(int LinkedFromCache, int MovedToCache, int CopiedToCache, long BytesCopied, IReadOnlyList<string> Problems);

    /// <summary>Makes the cache and the store agree, reporting each step through <paramref name="log"/>.</summary>
    public static SyncResult Sync(string cache, string store, Action<string> log)
    {
        var problems = new List<string>();
        var linked = 0;
        var moved = 0;
        long copied = 0;

        if (Path.GetFullPath(cache).TrimEnd('/') == Path.GetFullPath(store).TrimEnd('/'))
        {
            return new SyncResult(0, 0, 0, 0, problems);
        }

        Directory.CreateDirectory(Path.Combine(cache, "manifests"));
        Directory.CreateDirectory(Path.Combine(cache, "blobs"));
        var storeWritable = CanWrite(store);
        if (!storeWritable)
        {
            problems.Add($"the store {store} is not writable, so nothing can be linked into it; models are only copied into the cache");
        }

        // Cache to store: a model in the cache that the store lacks is linked into the store.
        foreach (var relative in storeWritable ? ManifestFiles(cache) : [])
        {
            var cacheManifest = Path.Combine(cache, "manifests", relative);
            var storeManifest = Path.Combine(store, "manifests", relative);
            if (Exists(storeManifest))
            {
                continue;
            }

            try
            {
                var blobs = BlobNames(cacheManifest);
                var missing = blobs.Where(blob => !File.Exists(Path.Combine(cache, "blobs", blob))).ToList();
                if (missing.Count > 0)
                {
                    problems.Add($"{relative}: the cache lacks {missing.Count} file(s), so it was not linked");
                    continue;
                }

                foreach (var blob in blobs)
                {
                    var storeBlob = Path.Combine(store, "blobs", blob);
                    if (!Exists(storeBlob))
                    {
                        Link(Path.Combine(cache, "blobs", blob), storeBlob);
                    }
                }

                Link(cacheManifest, storeManifest);
                linked++;
                log($"linked {relative} from the cache into the store");
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
            {
                problems.Add($"{relative}: {exception.Message}");
            }
        }

        var linkedBack = 0;

        // Both places: a store copy that is identical to the cached copy is replaced by a link to the cache, freeing the store's space.
        if (storeWritable)
        {
            foreach (var relative in ManifestFiles(cache))
            {
                var storeManifest = Path.Combine(store, "manifests", relative);
                var cacheManifest = Path.Combine(cache, "manifests", relative);
                if (!File.Exists(storeManifest) || IsLink(storeManifest) || !File.Exists(cacheManifest))
                {
                    continue;
                }

                try
                {
                    var blobs = BlobNames(cacheManifest);
                    var identical = File.ReadAllBytes(storeManifest).AsSpan().SequenceEqual(File.ReadAllBytes(cacheManifest))
                        && blobs.All(blob => File.Exists(Path.Combine(cache, "blobs", blob))
                            && new FileInfo(Path.Combine(store, "blobs", blob)) is var storeFile
                            && (IsLink(storeFile.FullName) || (storeFile.Exists && storeFile.Length == new FileInfo(Path.Combine(cache, "blobs", blob)).Length)));
                    if (!identical)
                    {
                        problems.Add($"{relative}: the store and the cache differ, so the store copy was kept");
                        continue;
                    }

                    foreach (var blob in blobs)
                    {
                        ReplaceWithLink(Path.Combine(store, "blobs", blob), Path.Combine(cache, "blobs", blob));
                    }

                    ReplaceWithLink(storeManifest, cacheManifest);
                    linkedBack++;
                    log($"linked {relative} in the store to its cached copy");
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
                {
                    problems.Add($"{relative}: {exception.Message}");
                }
            }
        }

        // Store to cache: a model only in the store is copied into the cache. With a writable store the store keeps links to the copies.
        var copiedOnly = 0;
        foreach (var relative in ManifestFiles(store))
        {
            var storeManifest = Path.Combine(store, "manifests", relative);
            var cacheManifest = Path.Combine(cache, "manifests", relative);
            if (IsLink(storeManifest) || Exists(cacheManifest))
            {
                continue;
            }

            try
            {
                var blobs = BlobNames(storeManifest);
                var copies = new List<(string Source, string Target)>();
                foreach (var blob in blobs)
                {
                    var storeBlob = Path.Combine(store, "blobs", blob);
                    var cacheBlob = Path.Combine(cache, "blobs", blob);
                    if (!File.Exists(storeBlob))
                    {
                        throw new IOException($"the store lacks file {blob}");
                    }

                    if (IsLink(storeBlob) || File.Exists(cacheBlob))
                    {
                        continue;
                    }

                    copied += CopyChecked(storeBlob, cacheBlob);
                    copies.Add((storeBlob, cacheBlob));
                }

                Directory.CreateDirectory(Path.GetDirectoryName(cacheManifest)!);
                File.Copy(storeManifest, cacheManifest, overwrite: false);

                if (!storeWritable)
                {
                    copiedOnly++;
                    log($"copied {relative} into the cache");
                    continue;
                }

                // Every file is now in the cache: replace the store's copies with links.
                foreach (var blob in blobs)
                {
                    ReplaceWithLink(Path.Combine(store, "blobs", blob), Path.Combine(cache, "blobs", blob));
                }

                ReplaceWithLink(storeManifest, cacheManifest);
                moved++;
                log($"moved {relative} into the cache and linked it back into the store");
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
            {
                problems.Add($"{relative}: {exception.Message}");
            }
        }

        return new SyncResult(linked + linkedBack, moved, copiedOnly, copied, problems);
    }

    /// <summary>True when this user can create files in the store's blobs folder.</summary>
    private static bool CanWrite(string store)
    {
        var folder = Path.Combine(store, "blobs");
        try
        {
            Directory.CreateDirectory(folder);
            var probe = Path.Combine(folder, $".iqtester-probe-{Guid.NewGuid():N}");
            File.WriteAllText(probe, string.Empty);
            File.Delete(probe);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Relative paths of every manifest under a root's manifests folder.</summary>
    private static IEnumerable<string> ManifestFiles(string root)
    {
        var folder = Path.Combine(root, "manifests");
        if (!Directory.Exists(folder))
        {
            return [];
        }

        return new DirectoryInfo(folder)
            .EnumerateFiles("*", SearchOption.AllDirectories)
            .Select(file => Path.GetRelativePath(folder, file.FullName))
            .ToList();
    }

    /// <summary>The blob file names (sha256-&lt;hex&gt;) a manifest refers to: its config and its layers.</summary>
    private static List<string> BlobNames(string manifestPath)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(manifestPath));
        var digests = new List<string>();
        if (document.RootElement.TryGetProperty("config", out var config) && config.TryGetProperty("digest", out var configDigest))
        {
            digests.Add(configDigest.GetString()!);
        }

        if (document.RootElement.TryGetProperty("layers", out var layers))
        {
            foreach (var layer in layers.EnumerateArray())
            {
                digests.Add(layer.GetProperty("digest").GetString()!);
            }
        }

        return digests.Select(digest => digest.Replace(':', '-')).Distinct().ToList();
    }

    /// <summary>Copies a file and checks the copy has the same length; a failed copy is removed and the error is thrown.</summary>
    private static long CopyChecked(string source, string target)
    {
        var length = new FileInfo(source).Length;
        File.Copy(source, target, overwrite: false);
        if (new FileInfo(target).Length != length)
        {
            File.Delete(target);
            throw new IOException($"copy of {Path.GetFileName(source)} did not match its size");
        }

        return length;
    }

    /// <summary>Replaces a regular file with a link to its copy. A file that is already a link is left alone.</summary>
    private static void ReplaceWithLink(string path, string target)
    {
        if (IsLink(path))
        {
            return;
        }

        File.Delete(path);
        Link(target, path);
    }

    private static void Link(string target, string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.CreateSymbolicLink(path, target);
    }

    /// <summary>True for a file or a link, including a link whose target is missing.</summary>
    private static bool Exists(string path) => File.Exists(path) || IsLink(path);

    private static bool IsLink(string path) => new FileInfo(path).LinkTarget is not null;
}
