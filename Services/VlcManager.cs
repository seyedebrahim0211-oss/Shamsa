namespace Shamsa.Services;

/// <summary>
/// The VLC playback engine (live hover preview, trim player). The installer no longer carries it: it is used from the app
/// folder when present (portable copy, installs from before 3.17) and otherwise from the data folder after an on-demand download.
/// </summary>
public static class VlcManager
{
    // Must match the VideoLAN.LibVLC.Windows package in Shamsa.csproj (same file, from nuget.org).
    internal const string Version = "3.0.21";

    public static readonly EnginePackage Package = new("پخش‌کنندهٔ VLC", $"videolan.libvlc.windows.{Version}.nupkg",
        $"https://api.nuget.org/v3-flatcontainer/videolan.libvlc.windows/{Version}/videolan.libvlc.windows.{Version}.nupkg",
        "814ac28de8ab1544e98816388858fbf1feadd386928742885728959b43c1b0ab", 89_989_754, "build/x64/", "libvlc.dll");

    private static string Bundled => Path.Combine(AppContext.BaseDirectory, "libvlc", "win-x64");
    private static string Local => Path.Combine(AppPaths.DataDir, "vlc-" + Version);

    /// <summary>Raised after the engine was installed while the app is running.</summary>
    public static event Action? Installed;

    public static string? Folder => new[] { Bundled, Local }.FirstOrDefault(d => File.Exists(Path.Combine(d, "libvlc.dll")));
    public static bool IsAvailable => Folder != null;

    /// <summary>Loads the native library; throws when it is not installed.</summary>
    public static void Initialize() =>
        LibVLCSharp.Shared.Core.Initialize(Folder ?? throw new FileNotFoundException("VLC is not installed."));

    public static async Task<(bool Success, string Message)> DownloadAsync(IProgress<string>? progress = null, CancellationToken ct = default)
    {
        if (IsAvailable) return (true, "پخش‌کنندهٔ VLC آمادهٔ استفاده است.");
        var result = await EngineDownload.InstallAsync(Package, Local, progress, ct);
        if (!result.Success) return result;
        // The first load reads some 350 new plugin files (slow with an antivirus): do it here, not on the UI thread.
        progress?.Report("آماده‌سازی پخش‌کننده برای بار اول…");
        try { await Task.Run(() => { Initialize(); using var warm = new LibVLCSharp.Shared.LibVLC("--quiet"); }); }
        catch (Exception ex)
        {
            AppLog.Error("VLC installed but does not load", ex);
            return (false, "پخش‌کنندهٔ VLC نصب شد ولی اجرا نشد: " + ex.Message);
        }
        Installed?.Invoke();
        return result;
    }
}
