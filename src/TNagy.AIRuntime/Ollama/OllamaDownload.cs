using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using TNagy.AIRuntime.Installation;

namespace TNagy.AIRuntime.Ollama;

/// <summary>
/// Installs one pinned Ollama release by downloading it from its GitHub release, into a folder of this library's own. Used by
/// <see cref="OllamaOptions.Download"/>. The download is verified against the SHA-256 digest GitHub publishes for the asset; an
/// asset without a published digest is refused.
/// </summary>
public sealed class OllamaDownloadOptions
{
    private static readonly Regex VersionPattern = new(@"^[0-9A-Za-z][0-9A-Za-z.+-]*$", RegexOptions.CultureInvariant);

    /// <summary>Downloads version <paramref name="version"/> into the default folder (see <see cref="DefaultDirectory"/>).</summary>
    /// <param name="version">The pinned release, for example "0.13.5" or "v0.13.5".</param>
    public OllamaDownloadOptions(string version) : this(version, DefaultDirectory())
    {
    }

    /// <param name="version">The pinned release, for example "0.13.5" or "v0.13.5".</param>
    /// <param name="directory">The folder the releases are installed into, one sub-folder per version.</param>
    public OllamaDownloadOptions(string version, string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(version);
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);

        var normalized = version.Trim();
        if (normalized.StartsWith('v') || normalized.StartsWith('V'))
        {
            normalized = normalized[1..];
        }

        if (!VersionPattern.IsMatch(normalized))
        {
            throw new ArgumentException($"'{version}' is not an Ollama release version, for example 0.13.5.", nameof(version));
        }

        Version = normalized;
        Directory = Path.GetFullPath(directory);
    }

    /// <summary>The pinned release without the leading "v", for example "0.13.5".</summary>
    public string Version { get; }

    /// <summary>The folder the releases are installed into. Each release is a sub-folder named by its version.</summary>
    public string Directory { get; }

    /// <summary>Deletes the other release folders in <see cref="Directory"/> after a successful install. Default true.</summary>
    public bool PruneOtherVersions { get; set; } = true;

    /// <summary>The GitHub endpoint that returns a release by tag; the tag is "v" plus <see cref="Version"/>.</summary>
    public Uri ReleasesEndpoint { get; set; } = new("https://api.github.com/repos/ollama/ollama/releases/tags/");

    /// <summary>The folder of the pinned release.</summary>
    public string VersionDirectory => Path.Combine(Directory, Version);

    /// <summary>The program of the pinned release, or null when it is not installed.</summary>
    public string? BinaryPath => OllamaDownloader.FindBinary(VersionDirectory);

    /// <summary>The default folder: TNagy.AIRuntime/ollama under the user's local application data.</summary>
    public static string DefaultDirectory() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TNagy.AIRuntime", "ollama");
}

/// <summary>Downloads, verifies and unpacks one Ollama release. Internal: reached through <see cref="OllamaProvider.InstallAsync"/>.</summary>
internal sealed class OllamaDownloader(HttpClient http, OllamaDownloadOptions options, ILogger logger)
{
    private const string DownloadsFolder = ".downloads";

    /// <summary>
    /// Makes the pinned release available and returns its program. The platform is a parameter so tests can choose one; the
    /// provider passes the running platform.
    /// </summary>
    public async Task<string> InstallAsync(bool windows, bool macOS, Architecture architecture, CancellationToken cancellationToken)
    {
        if (BinaryPath(options.VersionDirectory) is { } installed)
        {
            return installed;
        }

        var release = await GetReleaseAsync(cancellationToken);
        var assetName = AssetName(windows, macOS, architecture)
            ?? throw new InvalidOperationException($"Ollama {options.Version} has no download for {Describe(windows, macOS, architecture)}.");
        var asset = release.FirstOrDefault(candidate => candidate.Name == assetName)
            ?? throw new InvalidOperationException($"Ollama {options.Version} has no asset named {assetName}.");

        if (asset.Sha256 is null)
        {
            throw new InvalidDataException($"Ollama {options.Version} publishes no digest for {assetName}, so the download cannot be verified and is refused.");
        }

        Uri downloadUri = asset.Url;
        if (downloadUri.Scheme != Uri.UriSchemeHttps)
        {
            throw new InvalidDataException($"The download of {assetName} is not an https address and is refused.");
        }

        var downloads = Path.Combine(options.Directory, DownloadsFolder);
        Directory.CreateDirectory(downloads);
        var package = Path.Combine(downloads, assetName);
        try
        {
            logger.LogInformation("Downloading Ollama {Version} ({Asset})", options.Version, assetName);
            await DownloadVerifiedAsync(downloadUri, package, asset.Sha256, cancellationToken);

            var staging = options.VersionDirectory + ".staging-" + Guid.NewGuid().ToString("N");
            try
            {
                ReleaseArchive.Extract(package, staging);
                if (BinaryPath(staging) is null)
                {
                    throw new InvalidDataException($"The Ollama {options.Version} download has no program in it.");
                }

                if (Directory.Exists(options.VersionDirectory))
                {
                    Directory.Delete(options.VersionDirectory, recursive: true);
                }

                Directory.Move(staging, options.VersionDirectory);
            }
            finally
            {
                if (Directory.Exists(staging))
                {
                    Directory.Delete(staging, recursive: true);
                }
            }
        }
        finally
        {
            File.Delete(package);
            if (Directory.Exists(downloads) && !Directory.EnumerateFileSystemEntries(downloads).Any())
            {
                Directory.Delete(downloads);
            }
        }

        if (options.PruneOtherVersions)
        {
            Prune();
        }

        logger.LogInformation("Installed Ollama {Version} at {Path}", options.Version, options.VersionDirectory);
        return BinaryPath(options.VersionDirectory)!;
    }

    /// <summary>The program in an unpacked release, wherever this platform's archive puts it; null when there is none.</summary>
    internal static string? FindBinary(string directory)
    {
        string[] candidates = [Path.Combine(directory, "bin", "ollama"), Path.Combine(directory, "ollama"), Path.Combine(directory, "ollama.exe")];
        return candidates.FirstOrDefault(File.Exists);
    }

    /// <summary>
    /// The release asset for a platform. Linux ships <c>.tar.zst</c>, Windows a <c>.zip</c>, macOS a universal <c>.tgz</c>; the names
    /// are GitHub's. Null for an architecture Ollama does not ship.
    /// </summary>
    internal static string? AssetName(bool windows, bool macOS, Architecture architecture)
    {
        string? arch = architecture switch
        {
            Architecture.X64 => "amd64",
            Architecture.Arm64 => "arm64",
            _ => null,
        };

        if (arch is null)
        {
            return null;
        }

        if (windows)
        {
            return $"ollama-windows-{arch}.zip";
        }

        if (macOS)
        {
            return "ollama-darwin.tgz";
        }

        return $"ollama-linux-{arch}.tar.zst";
    }

    private static string? BinaryPath(string directory) => FindBinary(directory);

    private static string Describe(bool windows, bool macOS, Architecture architecture) =>
        $"{(windows ? "Windows" : macOS ? "macOS" : "Linux")} {architecture}";

    private async Task<List<ReleaseAsset>> GetReleaseAsync(CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(options.ReleasesEndpoint, "v" + options.Version));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("TNagy.AIRuntime", "1.0"));

        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"No Ollama release {options.Version} was found (HTTP {(int)response.StatusCode}).");
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var assets = new List<ReleaseAsset>();
        if (!document.RootElement.TryGetProperty("assets", out var items) || items.ValueKind != JsonValueKind.Array)
        {
            return assets;
        }

        foreach (var item in items.EnumerateArray())
        {
            var name = item.GetProperty("name").GetString();
            var url = item.GetProperty("browser_download_url").GetString();
            if (name is null || url is null || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
            {
                continue;
            }

            var digest = item.TryGetProperty("digest", out var digestItem) ? digestItem.GetString() : null;
            assets.Add(new ReleaseAsset(name, uri, Sha256FromDigest(digest)));
        }

        return assets;
    }

    /// <summary>The hex SHA-256 of a GitHub digest such as "sha256:ab12..."; null when there is none.</summary>
    internal static string? Sha256FromDigest(string? digest) =>
        digest is not null && digest.StartsWith("sha256:", StringComparison.Ordinal) && digest.Length > "sha256:".Length
            ? digest["sha256:".Length..].ToLowerInvariant()
            : null;

    private async Task DownloadVerifiedAsync(Uri uri, string destination, string expectedSha256, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("TNagy.AIRuntime", "1.0"));
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using (var source = await response.Content.ReadAsStreamAsync(cancellationToken))
        await using (var file = File.Create(destination))
        {
            var buffer = new byte[81920];
            int read;
            while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
            {
                await file.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                hash.AppendData(buffer, 0, read);
            }
        }

        var actual = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
        if (!string.Equals(actual, expectedSha256, StringComparison.Ordinal))
        {
            File.Delete(destination);
            throw new InvalidDataException($"The download of {uri.Segments.LastOrDefault()} does not match its published digest and was deleted.");
        }
    }

    /// <summary>Deletes the other release folders, keeping the pinned one. Only folders named like a version are touched.</summary>
    private void Prune()
    {
        foreach (var folder in System.IO.Directory.EnumerateDirectories(options.Directory))
        {
            var name = Path.GetFileName(folder);
            if (name == options.Version || name.StartsWith('.') || name.Contains(".staging-", StringComparison.Ordinal))
            {
                continue;
            }

            try
            {
                Directory.Delete(folder, recursive: true);
                logger.LogInformation("Removed the older Ollama release {Version}", name);
            }
            catch (IOException ex)
            {
                logger.LogWarning(ex, "Could not remove the older Ollama release at {Path}", folder);
            }
        }
    }

    private sealed record ReleaseAsset(string Name, Uri Url, string? Sha256);
}
