namespace Shamsa.Services;

public static class FfmpegManager
{
    private static readonly string LocalDir = Path.Combine(AppPaths.DataDir, "ffmpeg");

    /// <summary>Copy in the app folder: the portable package and installs from before 3.17.</summary>
    public static string BundledDir => Path.Combine(AppContext.BaseDirectory, "ffmpeg");

    /// <summary>Version of the bundled FFmpeg (ffmpeg\VERSION.txt written by the release build), or null.</summary>
    public static string? BundledVersion
    {
        get
        {
            try
            {
                string file = Path.Combine(BundledDir, "VERSION.txt");
                if (!File.Exists(file) || !File.Exists(Path.Combine(BundledDir, "ffmpeg.exe"))) return null;
                string v = File.ReadAllText(file).Trim();
                return v.Length is > 0 and < 32 ? v : null;
            }
            catch { return null; }
        }
    }

    /// <summary>The build the releases are tested with (also in release.yml), verified by SHA-256 before it is used.</summary>
    public static readonly EnginePackage Package = new("FFmpeg", "ffmpeg-9.1-full_build-shared.zip",
        "https://github.com/GyanD/codexffmpeg/releases/download/9.1/ffmpeg-9.1-full_build-shared.zip",
        "d010a19b78d5eae62dca8d4c7f195acd56dae8ed6fb85f72821edd9437da2898", 104_990_867, "bin/", "ffmpeg.exe");

    private static string? _cachedPath;
    private static DateTime _cachedAt = DateTime.MinValue;
    private static readonly object Gate = new();

    /// <summary>
    /// Finds ffmpeg.exe: the app's private copy, winget/scoop/choco installs, then PATH.
    /// PATH is re-read from the registry so a fresh `winget install` is detected without restarting.
    /// Result is cached for 30 s (it used to spawn `where.exe` on every call).
    /// </summary>
    public static string? GetFfmpegPath(bool refresh = false)
    {
        lock (Gate)
        {
            if (!refresh && _cachedPath != null && File.Exists(_cachedPath)) return _cachedPath;
            if (!refresh && _cachedPath == null && DateTime.UtcNow - _cachedAt < TimeSpan.FromSeconds(30)) return null;

            _cachedPath = Locate("ffmpeg.exe");
            _cachedAt = DateTime.UtcNow;
            return _cachedPath;
        }
    }

    public static string? GetFfprobePath()
    {
        string? ffmpeg = GetFfmpegPath();
        if (ffmpeg == null) return null;
        string probe = Path.Combine(Path.GetDirectoryName(ffmpeg)!, "ffprobe.exe");
        return File.Exists(probe) ? probe : Locate("ffprobe.exe");
    }

    public static bool IsAvailable() => GetFfmpegPath() != null;

    /// <summary>True when the copy in use is the one shipped with the installer.</summary>
    public static bool IsBundled(string? path) =>
        path != null && Path.GetFullPath(path).StartsWith(Path.GetFullPath(BundledDir), StringComparison.OrdinalIgnoreCase);

    private static string? Locate(string exeName)
    {
        foreach (var candidate in CandidatePaths(exeName))
        {
            try
            {
                if (File.Exists(candidate)) return candidate;
            }
            catch { }
        }
        return null;
    }

    private static IEnumerable<string> CandidatePaths(string exeName)
    {
        yield return Path.Combine(BundledDir, exeName);
        yield return Path.Combine(AppContext.BaseDirectory, exeName);
        yield return Path.Combine(LocalDir, exeName);

        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        yield return Path.Combine(localAppData, "Microsoft", "WinGet", "Links", exeName);
        yield return Path.Combine(userProfile, "scoop", "shims", exeName);
        yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "chocolatey", "bin", exeName);

        var pathDirs = new List<string>();
        foreach (var target in new[] { EnvironmentVariableTarget.Process, EnvironmentVariableTarget.User, EnvironmentVariableTarget.Machine })
        {
            string? value = null;
            try { value = Environment.GetEnvironmentVariable("PATH", target); } catch { }
            if (string.IsNullOrEmpty(value)) continue;
            pathDirs.AddRange(value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        }

        foreach (var dir in pathDirs.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string expanded;
            try { expanded = Environment.ExpandEnvironmentVariables(dir.Trim('"')); }
            catch { continue; }
            yield return Path.Combine(expanded, exeName);
        }

        // winget package folder (when the Links shim is missing)
        string wingetPackages = Path.Combine(localAppData, "Microsoft", "WinGet", "Packages");
        IEnumerable<string> found = Array.Empty<string>();
        try
        {
            if (Directory.Exists(wingetPackages))
            {
                found = Directory.EnumerateDirectories(wingetPackages, "*FFmpeg*")
                    .SelectMany(d => Directory.EnumerateFiles(d, exeName, new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 4 }))
                    .ToList();
            }
        }
        catch { }
        foreach (var f in found) yield return f;
    }

    public static async Task<(bool Success, string Message)> DownloadFfmpegAsync(IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var result = await EngineDownload.InstallAsync(Package, LocalDir, progress, ct);
        GetFfmpegPath(refresh: true);
        return result;
    }
}
