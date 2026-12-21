using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TNagy.AIRuntime.Installation;
using TNagy.AIRuntime.Ollama;

namespace TNagy.AIRuntime.Tests;

[TestClass]
public class OllamaDownloadTests
{
    private const string Release = "/repos/ollama/ollama/releases/tags/v0.13.5";
    private const string Asset = "ollama-darwin.tgz";
    private const string AssetPath = "/ollama/ollama/releases/download/v0.13.5/ollama-darwin.tgz";

    [DataTestMethod]
    [DataRow(true, false, Architecture.X64, "ollama-windows-amd64.zip")]
    [DataRow(true, false, Architecture.Arm64, "ollama-windows-arm64.zip")]
    [DataRow(false, true, Architecture.Arm64, "ollama-darwin.tgz")]
    [DataRow(false, false, Architecture.X64, "ollama-linux-amd64.tar.zst")]
    [DataRow(false, false, Architecture.Arm64, "ollama-linux-arm64.tar.zst")]
    [DataRow(false, false, Architecture.X86, null)]
    public void AssetName_IsTheReleaseAssetOfThePlatform(bool windows, bool macOS, Architecture architecture, string? expected)
    {
        Assert.AreEqual(expected, OllamaDownloader.AssetName(windows, macOS, architecture));
    }

    [TestMethod]
    public void Version_AcceptsAVPrefixAndRejectsPathsAndBlanks()
    {
        Assert.AreEqual("0.13.5", new OllamaDownloadOptions("v0.13.5", "x").Version);
        Assert.AreEqual("0.14.0-rc1", new OllamaDownloadOptions("0.14.0-rc1", "x").Version);
        Assert.ThrowsException<ArgumentException>(() => new OllamaDownloadOptions("../0.13.5", "x"));
        Assert.ThrowsException<ArgumentException>(() => new OllamaDownloadOptions("0.13 5", "x"));
        Assert.ThrowsException<ArgumentException>(() => new OllamaDownloadOptions("  ", "x"));
    }

    [TestMethod]
    public async Task InstallAsync_DownloadsVerifiesUnpacksAndReusesTheCopy()
    {
        using var temp = new TempDirectory();
        var archive = Tgz(("bin/ollama", "#!/bin/sh\n"), ("lib/ollama/libggml.so", "lib"));
        var handler = Handler(archive, digest: Sha256(archive));
        var options = new OllamaDownloadOptions("0.13.5", temp.Path);

        var binary = await Install(options, handler);

        Assert.AreEqual(Path.Combine(temp.Path, "0.13.5", "bin", "ollama"), binary);
        Assert.IsTrue(File.Exists(binary));
        Assert.IsTrue(File.Exists(Path.Combine(temp.Path, "0.13.5", "lib", "ollama", "libggml.so")));
        Assert.IsFalse(Directory.Exists(Path.Combine(temp.Path, ".downloads")), "The package is removed after it is unpacked.");

        var requestsAfterFirstInstall = handler.Requests.Count;
        Assert.AreEqual(binary, await Install(options, handler));
        Assert.AreEqual(requestsAfterFirstInstall, handler.Requests.Count, "An installed release is not downloaded again.");
    }

    [TestMethod]
    public async Task InstallAsync_RefusesAnAssetWithoutAPublishedDigest()
    {
        using var temp = new TempDirectory();
        var archive = Tgz(("bin/ollama", "x"));
        var handler = Handler(archive, digest: null);

        await Assert.ThrowsExceptionAsync<InvalidDataException>(() => Install(new OllamaDownloadOptions("0.13.5", temp.Path), handler));
        Assert.IsFalse(Directory.Exists(Path.Combine(temp.Path, "0.13.5")));
    }

    [TestMethod]
    public async Task InstallAsync_DeletesADownloadThatDoesNotMatchItsDigest()
    {
        using var temp = new TempDirectory();
        var archive = Tgz(("bin/ollama", "x"));
        var handler = Handler(archive, digest: new string('0', 64));

        await Assert.ThrowsExceptionAsync<InvalidDataException>(() => Install(new OllamaDownloadOptions("0.13.5", temp.Path), handler));
        Assert.IsFalse(Directory.Exists(Path.Combine(temp.Path, "0.13.5")));
        var downloads = Path.Combine(temp.Path, ".downloads");
        Assert.IsTrue(!Directory.Exists(downloads) || Directory.GetFiles(downloads).Length == 0, "The refused download is deleted.");
    }

    [TestMethod]
    public async Task InstallAsync_NeverWritesOutsideTheReleaseFolder()
    {
        using var temp = new TempDirectory();
        var archive = Tgz(("../escaped/ollama", "evil"), ("/absolute/ollama", "evil"), ("bin/ollama", "ok"));
        var handler = Handler(archive, digest: Sha256(archive));

        var binary = await Install(new OllamaDownloadOptions("0.13.5", temp.Path), handler);

        Assert.IsTrue(File.Exists(binary));
        Assert.IsFalse(Directory.Exists(Path.Combine(temp.Path, "escaped")));
        Assert.IsFalse(File.Exists("/absolute/ollama"));
    }

    [TestMethod]
    public async Task InstallAsync_RemovesOtherReleasesAndKeepsThePinnedOne()
    {
        using var temp = new TempDirectory();
        Directory.CreateDirectory(Path.Combine(temp.Path, "0.12.0", "bin"));
        File.WriteAllText(Path.Combine(temp.Path, "0.12.0", "bin", "ollama"), "old");
        var archive = Tgz(("bin/ollama", "new"));

        var binary = await Install(new OllamaDownloadOptions("0.13.5", temp.Path), Handler(archive, Sha256(archive)));

        Assert.IsTrue(File.Exists(binary));
        Assert.IsFalse(Directory.Exists(Path.Combine(temp.Path, "0.12.0")));
    }

    [TestMethod]
    public async Task InstallAsync_ReportsAMissingRelease()
    {
        using var temp = new TempDirectory();
        var handler = new FakeHandler(_ => FakeHandler.NotFound());

        var error = await Assert.ThrowsExceptionAsync<InvalidOperationException>(
            () => Install(new OllamaDownloadOptions("0.13.5", temp.Path), handler));
        StringAssert.Contains(error.Message, "0.13.5");
    }

    [TestMethod]
    public void Extract_UnpacksTheLinuxTarZstAsset()
    {
        using var temp = new TempDirectory();
        using var plain = new MemoryStream();
        using (var tar = new TarWriter(plain, leaveOpen: true))
        {
            tar.WriteEntry(new UstarTarEntry(TarEntryType.RegularFile, "bin/ollama")
            {
                DataStream = new MemoryStream(Encoding.UTF8.GetBytes("linux")),
                Mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
            });
            tar.WriteEntry(new UstarTarEntry(TarEntryType.SymbolicLink, "lib/ollama/libcuda.so")
            {
                LinkName = "libcuda.so.1",
            });
        }

        plain.Position = 0;
        var package = temp.File("ollama-linux-amd64.tar.zst");
        using (var output = File.Create(package))
        using (var compressed = new ZstdSharp.CompressionStream(output))
        {
            plain.CopyTo(compressed);
        }

        var destination = temp.File("unpacked");
        ReleaseArchive.Extract(package, destination);

        Assert.AreEqual("linux", File.ReadAllText(Path.Combine(destination, "bin", "ollama")));
        Assert.IsTrue(File.Exists(Path.Combine(destination, "bin", "ollama")));
    }

    /// <summary>Runs the download for macOS, so the same asset is chosen on every test machine.</summary>
    private static async Task<string> Install(OllamaDownloadOptions options, FakeHandler handler)
    {
        using var http = new HttpClient(handler);
        var downloader = new OllamaDownloader(http, options, NullLogger.Instance);
        return await downloader.InstallAsync(windows: false, macOS: true, Architecture.Arm64, CancellationToken.None);
    }

    /// <summary>A release listing the macOS asset, and the asset itself, with the given digest.</summary>
    private static FakeHandler Handler(byte[] archive, string? digest)
    {
        var assetJson = digest is null
            ? $$"""{"name":"{{Asset}}","browser_download_url":"https://github.com{{AssetPath}}"}"""
            : $$"""{"name":"{{Asset}}","browser_download_url":"https://github.com{{AssetPath}}","digest":"sha256:{{digest}}"}""";
        var releaseJson = $$"""{"tag_name":"v0.13.5","assets":[{{assetJson}}]}""";

        return new FakeHandler(request => request.RequestUri!.AbsolutePath switch
        {
            Release => FakeHandler.Json(releaseJson),
            AssetPath => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(archive) },
            _ => FakeHandler.NotFound(),
        });
    }

    private static string Sha256(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    /// <summary>A gzip-compressed tar of the given files; a name that starts with "/" or contains ".." is written as given.</summary>
    private static byte[] Tgz(params (string Name, string Content)[] files)
    {
        using var buffer = new MemoryStream();
        using (var gzip = new GZipStream(buffer, CompressionLevel.SmallestSize, leaveOpen: true))
        using (var tar = new TarWriter(gzip, leaveOpen: true))
        {
            foreach (var (name, content) in files)
            {
                var entry = new UstarTarEntry(TarEntryType.RegularFile, name)
                {
                    DataStream = new MemoryStream(Encoding.UTF8.GetBytes(content)),
                    Mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
                };
                tar.WriteEntry(entry);
            }
        }

        return buffer.ToArray();
    }
}
