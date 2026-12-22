using System.IO;
using System.IO.Compression;
using Shamsa.Desktop;
using Shamsa.Services;
using Xunit;

namespace Shamsa.Tests;

/// <summary>3.17: FFmpeg and VLC are downloaded on demand, pinned by SHA-256.</summary>
public class EngineDownloadTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "negar-engine-" + Guid.NewGuid().ToString("N"));
    public EngineDownloadTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, recursive: true); } catch { } }

    private static readonly EnginePackage Fake = new("x", "x.zip", "https://example.invalid/x.zip", new string('0', 64), 10, "bin/", "tool.exe");

    private string Zip(params string[] names)
    {
        string path = Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".zip");
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var name in names) { using var w = new StreamWriter(archive.CreateEntry(name).Open()); w.Write(name); }
        return path;
    }

    [Fact]
    public void KeepsOnlyTheEngineFolder()
    {
        string dest = Path.Combine(_dir, "engine");
        EngineDownload.Extract(Fake, Zip("top/bin/tool.exe", "top/bin/plugins/a.dll", "top/bin/tool.lib", "top/doc/readme.txt"), dest);
        Assert.Equal(new[] { Path.Combine("plugins", "a.dll"), "tool.exe" },
            Directory.GetFiles(dest, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(dest, f)).Order());
    }

    [Theory]
    [InlineData("bin/other.exe")]
    [InlineData("bin/../../evil.exe")]
    public void ABadPackageLeavesTheOldEngineInPlace(string name)
    {
        string dest = Path.Combine(_dir, "engine");
        Directory.CreateDirectory(dest);
        File.WriteAllText(Path.Combine(dest, "tool.exe"), "old");
        Assert.Throws<InvalidDataException>(() => EngineDownload.Extract(Fake, Zip(name), dest));
        Assert.Equal("old", File.ReadAllText(Path.Combine(dest, "tool.exe")));
        Assert.False(File.Exists(Path.Combine(_dir, "evil.exe")));
        Assert.False(Directory.Exists(dest + ".new"));
    }

    [Fact]
    public void PinsMatchTheProjectAndTheReleaseWorkflow()
    {
        string root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "Shamsa.csproj"))) root = Path.GetDirectoryName(root) ?? throw new DirectoryNotFoundException();
        Assert.Contains($"\"VideoLAN.LibVLC.Windows\" Version=\"{VlcManager.Version}\"", File.ReadAllText(Path.Combine(root, "Shamsa.csproj")));
        string workflow = File.ReadAllText(Path.Combine(root, ".github", "workflows", "release.yml"));
        Assert.Contains(FfmpegManager.Package.Url, workflow);
        Assert.Contains(FfmpegManager.Package.Sha256, workflow);
    }

    [Fact]
    public void IpClockSyncIsOptIn() => Assert.False(new DesktopSettings().Widgets.SyncSystemTimeZoneWithIp);

    /// <summary>Real download of both engines (about 190 MB): NEGAR_DOWNLOAD_ENGINES=1.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RealEnginesInstallAndLoad(bool ffmpeg)
    {
        if (Environment.GetEnvironmentVariable("NEGAR_DOWNLOAD_ENGINES") != "1") return;
        string dest = Path.Combine(_dir, "real");
        var (ok, message) = await EngineDownload.InstallAsync(ffmpeg ? FfmpegManager.Package : VlcManager.Package, dest);
        Assert.True(ok, message);
        if (ffmpeg)
        {
            using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Path.Combine(dest, "ffmpeg.exe"), "-version") { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true })!;
            Assert.Contains("ffmpeg version 9.1", await p.StandardOutput.ReadToEndAsync());
            Assert.True(File.Exists(Path.Combine(dest, "ffprobe.exe")));
        }
        else
        {
            LibVLCSharp.Shared.Core.Initialize(dest);
            using var vlc = new LibVLCSharp.Shared.LibVLC("--quiet");
            Assert.StartsWith("3.0.21", vlc.Version);
        }
    }
}