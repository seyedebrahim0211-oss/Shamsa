using System.Diagnostics;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Shamsa.Services;

/// <param name="SmallFileName">Optional app-only update package (no FFmpeg) used when the installed FFmpeg is already current.</param>
/// <param name="FfmpegVersion">FFmpeg version the release ships (from update.json); the small package needs the same one installed.</param>
/// <param name="FromMirror">True when this release was read from the user's update mirror instead of GitHub.</param>
public sealed record UpdateInfo(Version Version, string Tag, string FileName, Uri InstallerUrl,
                                 Uri ChecksumsUrl, string ReleasePage, long SizeBytes, string Notes, DateTime PublishedUtc,
                                 string? SmallFileName = null, Uri? SmallUrl = null, long SmallSize = 0,
                                 string? FfmpegVersion = null, Uri? UpdateJsonUrl = null, bool FromMirror = false);

/// <summary>
/// In-app Windows updater. Checks the official GitHub Release, verifies the installer against the
/// SHA-256 manifest published in the same release, stages it under LocalAppData and installs it
/// (interactive or silent with automatic relaunch). No user files or file names are uploaded —
/// the only request is an anonymous GET of the public release metadata.
/// </summary>
public static class UpdateService
{
    private const string Repo = "seyedebrahim0211-oss/Shamsa";
    private const string ApiUrl = "https://api.github.com/repos/" + Repo + "/releases/latest";
    private static readonly HttpClient Http = CreateClient();
    private static readonly SemaphoreSlim CheckGate = new(1, 1);
    private static readonly SemaphoreSlim DownloadGate = new(1, 1);
    private static DateTime _lastCheckedUtc = DateTime.MinValue;

    public static UpdateInfo? Latest { get; private set; }
    public static string? LastError { get; private set; }
    public static DateTime LastCheckedLocal => _lastCheckedUtc == DateTime.MinValue ? DateTime.MinValue : _lastCheckedUtc.ToLocalTime();
    public static Version CurrentVersion => Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0, 0);
    public static string UpdatesDirectory => Path.Combine(AppPaths.DataDir, "updates");
    private static string PendingMarker => Path.Combine(UpdatesDirectory, "pending-install.json");

    /// <summary>Raised (any thread) after a check finds a new version or a download finishes.</summary>
    public static event Action? StateChanged;

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(12) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"Shamsa-Windows-Updater/{CurrentVersion.ToString(3)}");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

    public static async Task<UpdateInfo?> CheckAsync(bool force = false, CancellationToken token = default)
    {
        await CheckGate.WaitAsync(token);
        try
        {
            if (!force && DateTime.UtcNow - _lastCheckedUtc < TimeSpan.FromHours(6))
                return Latest;

            UpdateInfo? found;
            try
            {
                using var response = await Http.GetAsync(ApiUrl, HttpCompletionOption.ResponseHeadersRead, token);
                response.EnsureSuccessStatusCode();
                await using var stream = await response.Content.ReadAsStreamAsync(token);
                using var json = await JsonDocument.ParseAsync(stream, cancellationToken: token);
                found = ReadRelease(json.RootElement, CurrentVersion);
                if (found?.UpdateJsonUrl != null)
                {
                    try { found = found with { FfmpegVersion = ReadManifest(await Http.GetStringAsync(found.UpdateJsonUrl, token)).Ffmpeg }; }
                    catch (Exception ex) when (ex is not OperationCanceledException) { AppLog.Warn("update.json unreadable: " + ex.Message); }
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !token.IsCancellationRequested && MirrorBase != null)
            {
                AppLog.Warn("GitHub unreachable, trying the update mirror: " + ex.Message);
                found = await CheckMirrorAsync(MirrorBase!, token);
            }
            Latest = found;
            LastError = null;
            _lastCheckedUtc = DateTime.UtcNow;
            StateChanged?.Invoke();
            return found;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LastError = ex.Message;
            AppLog.Warn("Checking updates failed: " + ex.Message);
            throw;
        }
        finally { CheckGate.Release(); }
    }

    internal static UpdateInfo? ReadRelease(JsonElement root, Version installed)
    {
        if (root.GetProperty("draft").GetBoolean() || root.GetProperty("prerelease").GetBoolean())
            throw new InvalidDataException("نسخه آزمایشی قابل نصب خودکار نیست.");
        string tag = root.GetProperty("tag_name").GetString() ?? "";
        if (!Regex.IsMatch(tag, @"^v[0-9]+\.[0-9]+\.[0-9]+$", RegexOptions.CultureInvariant)
            || !Version.TryParse(tag[1..], out var version))
            throw new InvalidDataException("نسخه انتشار نامعتبر است.");

        UpdateInfo? found = null;
        if (version > installed)
        {
            string fileName = $"Shamsa-Setup-{tag}-win-x64.exe";
            string smallName = $"Shamsa-Update-{tag}-win-x64.exe";
            Uri? installer = null, checksums = null, small = null, manifest = null;
            long size = 0, smallSize = 0;
            foreach (var asset in root.GetProperty("assets").EnumerateArray())
            {
                string name = asset.GetProperty("name").GetString() ?? "";
                string? url = asset.GetProperty("browser_download_url").GetString();
                if (url == null || !Uri.TryCreate(url, UriKind.Absolute, out var uri)
                    || uri.Scheme != Uri.UriSchemeHttps
                    || !uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
                    || uri.AbsolutePath != $"/{Repo}/releases/download/{tag}/{name}") continue;
                if (name == fileName)
                {
                    installer = uri;
                    size = asset.GetProperty("size").GetInt64();
                }
                else if (name == "SHA256SUMS.txt") checksums = uri;
                else if (name == smallName)
                {
                    small = uri;
                    smallSize = asset.GetProperty("size").GetInt64();
                }
                else if (name == "update.json") manifest = uri;
            }

            string notes = root.TryGetProperty("body", out var body) && body.ValueKind == JsonValueKind.String
                ? body.GetString() ?? string.Empty : string.Empty;
            if (notes.Length > 6000) notes = notes[..6000] + "…";
            DateTime published = root.TryGetProperty("published_at", out var p) && p.ValueKind == JsonValueKind.String
                && DateTime.TryParse(p.GetString(), null, System.Globalization.DateTimeStyles.AdjustToUniversal, out var d) ? d : DateTime.UtcNow;

            if (installer != null && checksums != null && size is > 0 and < 350_000_000)
                found = new UpdateInfo(version, tag, fileName, installer, checksums,
                    $"https://github.com/{Repo}/releases/tag/{tag}", size, notes.Trim(), published,
                    small != null && smallSize is > 0 and < 350_000_000 ? smallName : null, small, smallSize, null, manifest);
            else
                throw new InvalidDataException("نصب‌کننده رسمی و فایل SHA-256 در این انتشار موجود نیست.");
        }
        return found;
    }

    // ------------------------------------------------------------------ mirror and update.json

    /// <summary>The user's mirror folder (https, no query) or null.</summary>
    public static string? MirrorBase
    {
        get
        {
            string url = SettingsService.Current.UpdateMirrorUrl?.Trim().TrimEnd('/') ?? string.Empty;
            return IsValidMirror(url) ? url : null;
        }
    }

    public static bool IsValidMirror(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps
        && string.IsNullOrEmpty(u.Query) && string.IsNullOrEmpty(u.Fragment) && string.IsNullOrEmpty(u.UserInfo);

    public sealed record ManifestFile(string Name, long Size);
    public sealed record Manifest(string Tag, string Notes, DateTime PublishedUtc, string? Ffmpeg, IReadOnlyList<ManifestFile> Files);

    /// <summary>
    /// update.json published with every release (and copied to mirrors):
    /// {"tag":"v3.12.0","published":"…","ffmpeg":"9.1","notes":"…","files":[{"name":"…","size":123}]}.
    /// </summary>
    public static Manifest ReadManifest(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        string tag = root.GetProperty("tag").GetString() ?? string.Empty;
        if (!Regex.IsMatch(tag, @"^v[0-9]+\.[0-9]+\.[0-9]+$", RegexOptions.CultureInvariant))
            throw new InvalidDataException("نسخهٔ فایل update.json نامعتبر است.");
        string notes = root.TryGetProperty("notes", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() ?? "" : "";
        DateTime published = root.TryGetProperty("published", out var p) && p.ValueKind == JsonValueKind.String
            && DateTime.TryParse(p.GetString(), null, System.Globalization.DateTimeStyles.AdjustToUniversal, out var d) ? d : DateTime.UtcNow;
        string? ffmpeg = root.TryGetProperty("ffmpeg", out var f) && f.ValueKind == JsonValueKind.String ? f.GetString() : null;
        var files = new List<ManifestFile>();
        if (root.TryGetProperty("files", out var arr) && arr.ValueKind == JsonValueKind.Array)
            foreach (var item in arr.EnumerateArray())
            {
                string name = item.GetProperty("name").GetString() ?? "";
                // plain file names only: a mirror must never point us at another path
                if (name.Length == 0 || name.IndexOfAny(new[] { '/', '\\', ':' }) >= 0 || name.Contains("..")) continue;
                files.Add(new ManifestFile(name, item.GetProperty("size").GetInt64()));
            }
        return new Manifest(tag, notes.Length > 6000 ? notes[..6000] + "…" : notes, published, ffmpeg, files);
    }

    private static async Task<UpdateInfo?> CheckMirrorAsync(string mirror, CancellationToken token)
    {
        var manifest = ReadManifest(await Http.GetStringAsync(mirror + "/update.json", token));
        if (!Version.TryParse(manifest.Tag[1..], out var version) || version <= CurrentVersion) return null;
        string fileName = $"Shamsa-Setup-{manifest.Tag}-win-x64.exe";
        string smallName = $"Shamsa-Update-{manifest.Tag}-win-x64.exe";
        var full = manifest.Files.FirstOrDefault(x => x.Name == fileName) ?? throw new InvalidDataException("فایل نصب در آینه نیست.");
        var small = manifest.Files.FirstOrDefault(x => x.Name == smallName);
        if (full.Size is <= 0 or >= 350_000_000) throw new InvalidDataException("حجم فایل نصب در آینه نامعتبر است.");
        return new UpdateInfo(version, manifest.Tag, fileName, new Uri(mirror + "/" + fileName), new Uri(mirror + "/SHA256SUMS.txt"),
            $"https://github.com/{Repo}/releases/tag/{manifest.Tag}", full.Size, manifest.Notes.Trim(), manifest.PublishedUtc,
            small?.Size is > 0 and < 350_000_000 ? smallName : null, small != null ? new Uri(mirror + "/" + smallName) : null, small?.Size ?? 0,
            manifest.Ffmpeg, null, FromMirror: true);
    }

    /// <summary>
    /// The file to download: the small app-only package when the installed FFmpeg matches the release's,
    /// otherwise the full installer (which also brings FFmpeg).
    /// </summary>
    public static (string Name, Uri Url, long Size) ChooseAsset(UpdateInfo release, string? installedFfmpeg)
    {
        if (release.SmallFileName != null && release.SmallUrl != null && release.SmallSize > 0
            && release.FfmpegVersion != null && string.Equals(release.FfmpegVersion, installedFfmpeg, StringComparison.OrdinalIgnoreCase))
            return (release.SmallFileName, release.SmallUrl, release.SmallSize);
        return (release.FileName, release.InstallerUrl, release.SizeBytes);
    }

    private static (string Name, Uri Url, long Size) ChooseAsset(UpdateInfo release) => ChooseAsset(release, FfmpegManager.BundledVersion);

    /// <summary>Where the verified installer for this release is (or will be) staged.</summary>
    public static string StagedInstallerPath(UpdateInfo release) => Path.Combine(UpdatesDirectory, ChooseAsset(release).Name);

    private static async Task<string> ExpectedSha256Async(UpdateInfo release, string fileName, CancellationToken token)
    {
        byte[] sums;
        string sig;
        try
        {
            sums = await Http.GetByteArrayAsync(release.ChecksumsUrl, token);
            sig = await Http.GetStringAsync(release.ChecksumsUrl + ".sig", token);
        }
        catch (HttpRequestException) when (!release.FromMirror && MirrorBase is { } mirror)
        {
            sums = await Http.GetByteArrayAsync(mirror + "/SHA256SUMS.txt", token);
            sig = await Http.GetStringAsync(mirror + "/SHA256SUMS.txt.sig", token);
        }
        if (sums.Length > 64 * 1024 || !UpdateSignature.Verify(sums, sig))
            throw new InvalidDataException("امضای دیجیتال فهرست به‌روزرسانی معتبر نیست؛ این نسخه از ناشر رسمی نیست و نصب نمی‌شود.");
        string manifest = System.Text.Encoding.UTF8.GetString(sums);
        return ParseChecksum(manifest, fileName) ?? throw new InvalidDataException("هش معتبر فایل نصب در فهرست SHA-256 پیدا نشد.");
    }

    internal static string? ParseChecksum(string manifest, string fileName)
    {
        foreach (var line in manifest.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var m = Regex.Match(line.Trim(), @"^(?<hash>[a-fA-F0-9]{64})\s+\*?(?<name>\S+)$");
            if (m.Success && m.Groups["name"].Value == fileName)
                return m.Groups["hash"].Value.ToLowerInvariant();
        }
        return null;
    }

    private static async Task<bool> VerifyAsync(string path, string hex, CancellationToken token)
    {
        if (!File.Exists(path)) return false;
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, useAsync: true);
        byte[] hash = await SHA256.HashDataAsync(stream, token);
        return Convert.ToHexString(hash).Equals(hex, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Downloads (resuming nothing, always re-verified) and returns the path of a SHA-256 verified installer.</summary>
    public static async Task<string> DownloadVerifiedAsync(UpdateInfo release,
        IProgress<string>? progress = null, CancellationToken token = default, IProgress<double>? percent = null)
    {
        await DownloadGate.WaitAsync(token);
        string temp = string.Empty;
        try
        {
            Directory.CreateDirectory(UpdatesDirectory);
            var (assetName, assetUrl, assetSize) = ChooseAsset(release);
            string output = Path.Combine(UpdatesDirectory, assetName);
            string expected = await ExpectedSha256Async(release, assetName, token);
            if (await VerifyAsync(output, expected, token))
            {
                progress?.Report("نسخه جدید قبلاً دانلود و بررسی شده است.");
                percent?.Report(100);
                return output;
            }
            if (assetName != release.FileName)
                progress?.Report($"بستهٔ به‌روزرسانی کوچک ({FileKinds.FormatSize(assetSize)}) دانلود می‌شود؛ FFmpeg نصب‌شده همان نسخهٔ لازم است.");

            temp = Path.Combine(UpdatesDirectory, Guid.NewGuid().ToString("N") + ".part");
            HttpResponseMessage response;
            try
            {
                response = await Http.GetAsync(assetUrl, HttpCompletionOption.ResponseHeadersRead, token);
                response.EnsureSuccessStatusCode();
            }
            catch (HttpRequestException ex) when (!release.FromMirror && MirrorBase is { } mirror)
            {
                AppLog.Warn("Download from GitHub failed, using the mirror: " + ex.Message);
                response = await Http.GetAsync(new Uri(mirror + "/" + assetName), HttpCompletionOption.ResponseHeadersRead, token);
                response.EnsureSuccessStatusCode();
            }
            using var _response = response;
            if (response.Content.Headers.ContentLength is long contentLength && contentLength != assetSize)
                throw new InvalidDataException("حجم فایل نصب با انتشار رسمی مطابقت ندارد.");

            long readTotal = 0;
            int lastPercent = -1;
            await using (var dest = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
            await using (var src = await response.Content.ReadAsStreamAsync(token))
            {
                var buffer = new byte[65536];
                int read;
                while ((read = await src.ReadAsync(buffer, token)) > 0)
                {
                    readTotal += read;
                    if (readTotal > assetSize)
                        throw new InvalidDataException("اندازه دانلود از حجم رسمی بیشتر است.");
                    await dest.WriteAsync(buffer.AsMemory(0, read), token);
                    int pct = (int)(readTotal * 100 / assetSize);
                    if (pct != lastPercent)
                    {
                        lastPercent = pct;
                        percent?.Report(pct);
                        progress?.Report($"دانلود نسخه {release.Version}: {pct}٪ ({FileKinds.FormatSize(readTotal)} از {FileKinds.FormatSize(assetSize)})");
                    }
                }
            }
            progress?.Report("در حال بررسی امنیتی SHA-256…");
            if (readTotal != assetSize || !await VerifyAsync(temp, expected, token))
                throw new InvalidDataException("تأیید امنیت SHA-256 ناموفق بود؛ نصب انجام نمی‌شود.");
            File.Move(temp, output, overwrite: true);
            temp = string.Empty;
            CleanupOldInstallers(keep: output);
            progress?.Report("دانلود و بررسی SHA-256 موفق بود؛ آماده نصب.");
            StateChanged?.Invoke();
            return output;
        }
        finally
        {
            if (!string.IsNullOrEmpty(temp)) { try { File.Delete(temp); } catch { } }
            DownloadGate.Release();
        }
    }

    [Obsolete("Use HasStagedDownload. The checksum is verified before launching the installer.")]
    public static bool HasVerifiedDownload(UpdateInfo release) => HasStagedDownload(release);

    public static bool HasStagedDownload(UpdateInfo release)
    {
        try
        {
            var (name, _, size) = ChooseAsset(release);
            var file = Path.Combine(UpdatesDirectory, name);
            return File.Exists(file) && new FileInfo(file).Length == size;
        }
        catch { return false; }
    }

    /// <summary>
    /// Re-verifies and starts the installer. Silent mode uses Inno Setup /VERYSILENT; the installer
    /// relaunches Shamsa with --updated afterwards. The caller must exit the app right after this returns.
    /// </summary>
    public static async Task LaunchInstallerAsync(string verifiedInstaller, UpdateInfo release, bool silent, CancellationToken token = default)
    {
        string full = Path.GetFullPath(verifiedInstaller);
        string name = Path.GetFileName(full);
        bool known = name == release.FileName || name == release.SmallFileName;
        if (!known || !full.Equals(Path.GetFullPath(Path.Combine(UpdatesDirectory, name)), StringComparison.OrdinalIgnoreCase) || !File.Exists(full))
            throw new InvalidOperationException("مسیر نصب‌کننده معتبر نیست.");
        // Defence against a swapped file between download and launch: the file stays open without write or
        // delete sharing from the hash check until the installer process has started.
        string expected = await ExpectedSha256Async(release, name, token);
        using var guard = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, useAsync: true);
        if (!Convert.ToHexString(await SHA256.HashDataAsync(guard, token)).Equals(expected, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("فایل نصب پس از دانلود تغییر کرده است؛ نصب متوقف شد.");
        // Signed app ⇒ the update must carry a valid signature from the same publisher.
        string? refused = SignatureCheck.UpdatePolicy(SignatureCheck.Check(Environment.ProcessPath), SignatureCheck.Check(full));
        if (refused != null)
        {
            AppLog.Warn("Update refused by signature policy: " + refused);
            throw new InvalidDataException(refused + " نصب متوقف شد.");
        }

        Shamsa.Desktop.SettingsBackups.Create("پیش از به‌روزرسانی به " + release.Version);
        WritePendingMarker(release);
        string args = silent
            ? "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS /SP- /LOG"
            : "/CLOSEAPPLICATIONS /NORESTART";
        _ = Process.Start(new ProcessStartInfo { FileName = full, Arguments = args, UseShellExecute = true })
            ?? throw new InvalidOperationException("اجرای نصب‌کننده ممکن نشد.");
        AppLog.Info($"Launched {(silent ? "silent" : "interactive")} installer for {release.Version}");
    }

    private sealed record PendingInstall(string Version, string Notes, DateTime StartedUtc);

    private static void WritePendingMarker(UpdateInfo release)
    {
        try
        {
            Directory.CreateDirectory(UpdatesDirectory);
            File.WriteAllText(PendingMarker, JsonSerializer.Serialize(new PendingInstall(release.Version.ToString(3), release.Notes, DateTime.UtcNow)));
        }
        catch (Exception ex) { AppLog.Warn("Could not write update marker: " + ex.Message); }
    }

    /// <summary>
    /// Called at startup. Returns a user-facing message when an update was just installed (or failed),
    /// otherwise null. Also removes stale installers once the new version runs.
    /// </summary>
    public static string? ConsumePostUpdateMessage()
    {
        try
        {
            if (!File.Exists(PendingMarker)) return null;
            var pending = JsonSerializer.Deserialize<PendingInstall>(File.ReadAllText(PendingMarker));
            File.Delete(PendingMarker);
            if (pending == null || !Version.TryParse(pending.Version, out var target)) return null;
            if (CurrentVersion >= target)
            {
                CleanupOldInstallers(keep: null);
                string firstLine = pending.Notes.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .FirstOrDefault(l => !l.StartsWith('#')) ?? string.Empty;
                return $"✅ نگارخانه به نسخه {CurrentVersion.ToString(3)} به‌روزرسانی شد." + (firstLine.Length > 0 ? " " + firstLine.TrimStart('-', '*', ' ') : "");
            }
            if (DateTime.UtcNow - pending.StartedUtc < TimeSpan.FromDays(2))
                return $"⚠️ نصب نسخه {pending.Version} کامل نشد؛ نسخه {CurrentVersion.ToString(3)} همچنان فعال است و تنظیمات شما دست‌نخورده است.";
        }
        catch (Exception ex) { AppLog.Warn("Reading update marker failed: " + ex.Message); }
        return null;
    }

    private static void CleanupOldInstallers(string? keep)
    {
        try
        {
            if (!Directory.Exists(UpdatesDirectory)) return;
            foreach (var file in Directory.EnumerateFiles(UpdatesDirectory, "Shamsa-*-v*-win-x64.exe"))
                if (keep == null || !file.Equals(keep, StringComparison.OrdinalIgnoreCase))
                    try { File.Delete(file); } catch { }
            foreach (var part in Directory.EnumerateFiles(UpdatesDirectory, "*.part"))
                try { if (DateTime.UtcNow - File.GetLastWriteTimeUtc(part) > TimeSpan.FromHours(1)) File.Delete(part); } catch { }
        }
        catch { }
    }

    // ------------------------------------------------------------------ idle detection for smart install

    [StructLayout(LayoutKind.Sequential)]
    private struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }

    [DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LASTINPUTINFO info);

    /// <summary>Time since the last keyboard/mouse input on this session.</summary>
    public static TimeSpan GetUserIdleTime()
    {
        var info = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
        if (!GetLastInputInfo(ref info)) return TimeSpan.Zero;
        uint idleMs = unchecked((uint)Environment.TickCount - info.dwTime);
        return TimeSpan.FromMilliseconds(idleMs);
    }
}
