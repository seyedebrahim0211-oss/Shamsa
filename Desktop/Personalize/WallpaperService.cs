using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Shamsa.Services;

namespace Shamsa.Desktop.Personalize;

public enum WallpaperFit { Fill, Fit, Stretch, Center, Tile, Span }

/// <summary>Desktop wallpaper (per-user SPI + HKCU\Control Panel\Desktop), solid color, slideshow, Bing and lock screen.</summary>
public static class WallpaperService
{
    public const string Group = "wallpaper";
    private const string DesktopKey = @"Control Panel\Desktop";
    private const string ColorsKey = @"Control Panel\Colors";

    public static readonly string[] ImageExtensions = { ".jpg", ".jpeg", ".png", ".bmp", ".gif", ".jfif", ".webp", ".avif", ".heic", ".tif", ".tiff" };

    public static string DialogFilter => "تصاویر|" + string.Join(";", ImageExtensions.Select(e => "*" + e));

    /// <summary>Raised after Negarkhaneh changed the wallpaper or the background colour.</summary>
    public static event Action? WallpaperChanged;

    public static string FitName(WallpaperFit f) => f switch
    {
        WallpaperFit.Fill => "پر کردن",
        WallpaperFit.Fit => "جا دادن",
        WallpaperFit.Stretch => "کشیدن",
        WallpaperFit.Center => "وسط",
        WallpaperFit.Tile => "کاشی‌کاری",
        WallpaperFit.Span => "گسترده روی همه نمایشگرها",
        _ => f.ToString()
    };

    public static (string Style, string Tile) StyleValues(WallpaperFit f) => f switch
    {
        WallpaperFit.Fill => ("10", "0"),
        WallpaperFit.Fit => ("6", "0"),
        WallpaperFit.Stretch => ("2", "0"),
        WallpaperFit.Center => ("0", "0"),
        WallpaperFit.Tile => ("0", "1"),
        WallpaperFit.Span => ("22", "0"),
        _ => ("10", "0")
    };

    public static WallpaperFit CurrentFit()
    {
        string style = PersonalizeStore.Read(DesktopKey, "WallpaperStyle") as string ?? "10";
        string tile = PersonalizeStore.Read(DesktopKey, "TileWallpaper") as string ?? "0";
        if (tile == "1") return WallpaperFit.Tile;
        return style switch { "6" => WallpaperFit.Fit, "2" => WallpaperFit.Stretch, "0" => WallpaperFit.Center, "22" => WallpaperFit.Span, _ => WallpaperFit.Fill };
    }

    public static string CurrentWallpaper() => PersonalizeNative.GetCurrentWallpaper();

    /// <summary>The picture on the desktop right now, also when it was changed outside Negarkhaneh. Null for a plain colour.</summary>
    public static string? ActiveImage()
    {
        string current = CurrentWallpaper();
        var a = PersonalizeStore.Data.Applied;
        if (string.Equals(current, a.WallpaperFile, StringComparison.OrdinalIgnoreCase) && File.Exists(a.WallpaperPath)) return a.WallpaperPath;
        return File.Exists(current) ? current : null;
    }

    /// <summary>
    /// Windows only shows JPEG, PNG and BMP reliably; WebP, HEIC, GIF or a wrongly named file gives a black desktop.
    /// Those are converted once to a JPEG in Negarkhaneh's own folder. The content decides, not the extension.
    /// </summary>
    internal static string PrepareForWindows(string path)
    {
        BitmapSource? frame = null;
        try
        {
            using var probe = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var decoder = BitmapDecoder.Create(probe, BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
            string ext = Path.GetExtension(path).ToLowerInvariant();
            bool matches = decoder switch
            {
                JpegBitmapDecoder => ext is ".jpg" or ".jpeg",
                PngBitmapDecoder => ext == ".png",
                BmpBitmapDecoder => ext == ".bmp",
                _ => false
            };
            if (matches) return path;
            probe.Position = 0;
            frame = BitmapDecoder.Create(probe, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
        }
        catch (Exception ex) when (ex is NotSupportedException or FileFormatException or COMException or ArgumentException or OverflowException)
        {
            AppLog.Info("Wallpaper needs FFmpeg to open: " + ex.Message);
        }

        var info = new FileInfo(path);
        string id = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"{info.FullName}|{info.Length}|{info.LastWriteTimeUtc.Ticks}")))[..16].ToLowerInvariant();
        string output = Path.Combine(PersonalizeStore.WallpapersDir, "converted-" + id + ".jpg");
        if (File.Exists(output)) return output;
        Directory.CreateDirectory(PersonalizeStore.WallpapersDir);
        string temp = output + ".tmp.jpg";
        try
        {
            if (frame != null)
            {
                var encoder = new JpegBitmapEncoder { QualityLevel = 95 };
                encoder.Frames.Add(BitmapFrame.Create(new FormatConvertedBitmap(frame, PixelFormats.Bgr24, null, 0)));
                using var target = File.Create(temp);
                encoder.Save(target);
            }
            else ConvertWithFfmpeg(path, temp);
            File.Move(temp, output, overwrite: true);
            return output;
        }
        finally { try { File.Delete(temp); } catch (IOException) { } }
    }

    private static void ConvertWithFfmpeg(string input, string output)
    {
        const string unreadable = "این قالب تصویر روی رایانهٔ شما باز نمی‌شود. تصویر را به JPG یا PNG تبدیل کنید.";
        string? exe = FfmpegManager.GetFfmpegPath();
        if (exe == null) throw new InvalidDataException(unreadable);
        var start = new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true };
        foreach (var arg in new[] { "-hide_banner", "-loglevel", "error", "-nostdin", "-y", "-protocol_whitelist", "file,pipe", "-i", input, "-frames:v", "1", "-q:v", "2", output })
            start.ArgumentList.Add(arg);
        using var process = System.Diagnostics.Process.Start(start) ?? throw new InvalidDataException(unreadable);
        if (!process.WaitForExit(20_000)) { process.Kill(true); throw new InvalidDataException(unreadable); }
        if (process.ExitCode != 0 || !File.Exists(output)) throw new InvalidDataException(unreadable);
    }

    // IDesktopWallpaper numbers its positions differently from the registry.
    internal static int ShellPosition(WallpaperFit f) => f switch
    {
        WallpaperFit.Center => 0, WallpaperFit.Tile => 1, WallpaperFit.Stretch => 2, WallpaperFit.Fit => 3, WallpaperFit.Span => 5, _ => 4
    };

    private const string SpotlightKey = @"Software\Microsoft\Windows\CurrentVersion\DesktopSpotlight\Settings";
    private const string BackgroundsKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Wallpapers";

    /// <summary>Windows Spotlight replaces any other wallpaper within a day; choosing a picture switches it off (undoable).</summary>
    private static void EndSpotlight()
    {
        if (PersonalizeStore.Read(SpotlightKey, "EnabledState") is not 1) return;
        PersonalizeStore.Write(Group, SpotlightKey, "EnabledState", 0, RegistryValueKind.DWord);
        PersonalizeStore.Write(Group, BackgroundsKey, "BackgroundType", 0, RegistryValueKind.DWord);
    }

    private static void RememberOriginal()
    {
        var d = PersonalizeStore.Data;
        if (d.OriginalWallpaper == null)
        {
            d.OriginalWallpaper = CurrentWallpaper();
            PersonalizeStore.Save();
        }
    }

    /// <summary>Sets the desktop wallpaper image and fit. Throws on failure (nothing is changed when the file is missing).</summary>
    public static void SetWallpaper(string path, WallpaperFit fit)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("تصویر پیدا نشد.", path);
        if (PersonalizeNative.WallpaperLockedByPolicy())
            throw new InvalidOperationException("تصویر زمینهٔ این رایانه با سیاست سازمان قفل شده است و هیچ برنامه‌ای نمی‌تواند عوضش کند.");
        path = Path.GetFullPath(path);
        string file = PrepareForWindows(path);
        RememberOriginal();
        EndSpotlight();
        var (style, tile) = StyleValues(fit);
        PersonalizeStore.Write(Group, DesktopKey, "WallpaperStyle", style, RegistryValueKind.String);
        PersonalizeStore.Write(Group, DesktopKey, "TileWallpaper", tile, RegistryValueKind.String);
        // The shell interface first; the classic call when Explorer is not running or did not take the picture.
        if (!PersonalizeNative.TrySetWallpaperByShell(file, ShellPosition(fit)) || !Shows(file))
        {
            if (!PersonalizeNative.SystemParametersInfo(PersonalizeNative.SPI_SETDESKWALLPAPER, 0, file,
                    PersonalizeNative.SPIF_UPDATEINIFILE | PersonalizeNative.SPIF_SENDCHANGE))
                throw new InvalidOperationException("ویندوز تصویر زمینه را نپذیرفت (کد " + Marshal.GetLastWin32Error() + ").");
            if (!Shows(file)) throw new InvalidOperationException("ویندوز تصویر زمینه را عوض نکرد. شاید برنامهٔ دیگری آن را کنترل می‌کند.");
        }
        if (PersonalizeNative.EnsureBackgroundImagesVisible()) AppLog.Info("Windows was hiding background images; switched on");
        var a = PersonalizeStore.Data.Applied;
        a.WallpaperPath = path; a.WallpaperFile = file; a.WallpaperStyle = fit.ToString(); a.SolidColorHex = null;
        PersonalizeStore.Save();
        WallpaperChanged?.Invoke();
        var preset = DesktopThemePresets.All.FirstOrDefault(p => string.Equals(p.DisplayWallpaper, path, StringComparison.OrdinalIgnoreCase));
        UpdateIconPalette(preset?.Id, preset?.Accent ?? SampleAccent(path));
    }

    private static bool Shows(string file) => string.Equals(CurrentWallpaper(), file, StringComparison.OrdinalIgnoreCase);

    internal static void SetStaticWallpaper(string path, WallpaperFit fit)
    {
        SetWallpaper(path, fit);
        EndRotation();
    }

    // A picture or colour chosen by hand must stay: the slideshow and the daily picture end.
    private static void EndRotation()
    {
        StopSlideshow();
        var slides = PersonalizeStore.Data.Slideshow;
        slides.Enabled = false; slides.BingDaily = false;
        PersonalizeStore.Save();
    }

    /// <summary>Removes the image and shows a solid desktop color.</summary>
    public static void SetSolidColor(Color c)
    {
        if (PersonalizeNative.WallpaperLockedByPolicy())
            throw new InvalidOperationException("پس‌زمینهٔ این رایانه با سیاست سازمان قفل شده است.");
        RememberOriginal();
        EndSpotlight();
        PersonalizeStore.Write(Group, ColorsKey, "Background", $"{c.R} {c.G} {c.B}", RegistryValueKind.String);
        PersonalizeNative.SetSysColors(1, new[] { PersonalizeNative.COLOR_DESKTOP }, new[] { c.R | (c.G << 8) | (c.B << 16) });
        if (!PersonalizeNative.SystemParametersInfo(PersonalizeNative.SPI_SETDESKWALLPAPER, 0, "",
                PersonalizeNative.SPIF_UPDATEINIFILE | PersonalizeNative.SPIF_SENDCHANGE))
            throw new InvalidOperationException("ویندوز رنگ زمینه را نپذیرفت (کد " + Marshal.GetLastWin32Error() + ").");
        var a = PersonalizeStore.Data.Applied;
        a.SolidColorHex = $"#{c.R:X2}{c.G:X2}{c.B:X2}"; a.WallpaperPath = null; a.WallpaperFile = null;
        UpdateIconPalette(null, a.SolidColorHex);
        EndRotation();
        WallpaperChanged?.Invoke();
    }

    /// <summary>Restores the wallpaper, fit and background color the user had before.</summary>
    public static void Reset()
    {
        var d = PersonalizeStore.Data;
        StopSlideshow();
        d.Slideshow.Enabled = false; d.Slideshow.BingDaily = false;
        PersonalizeStore.Restore(Group);
        string? orig = d.OriginalWallpaper;
        try
        {
            var bg = PersonalizeStore.Read(ColorsKey, "Background") as string;
            if (bg != null)
            {
                var p = bg.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(x => int.TryParse(x, out int v) ? v : 0).ToArray();
                if (p.Length == 3) PersonalizeNative.SetSysColors(1, new[] { PersonalizeNative.COLOR_DESKTOP }, new[] { p[0] | (p[1] << 8) | (p[2] << 16) });
            }
            if (orig != null)
                PersonalizeNative.SystemParametersInfo(PersonalizeNative.SPI_SETDESKWALLPAPER, 0, orig,
                    PersonalizeNative.SPIF_UPDATEINIFILE | PersonalizeNative.SPIF_SENDCHANGE);
        }
        catch (Exception ex) { AppLog.Warn("Wallpaper reset: " + ex.Message); }
        d.OriginalWallpaper = null;
        d.Applied.WallpaperPath = null; d.Applied.WallpaperFile = null; d.Applied.SolidColorHex = null;
        PersonalizeStore.Save();
        UpdateIconPalette(null, null);
        WallpaperChanged?.Invoke();
    }

    // A small local thumbnail is enough to choose a recurring colour without reading a full-resolution surface.
    internal static string? SampleAccent(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            var image = new BitmapImage();
            image.BeginInit(); image.StreamSource = stream; image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = 48; image.DecodePixelHeight = 32; image.EndInit();
            var source = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
            var pixels = new byte[source.PixelWidth * source.PixelHeight * 4];
            source.CopyPixels(pixels, source.PixelWidth * 4, 0);
            var bins = new Dictionary<int, (double Weight, int Count, int R, int G, int B)>();
            for (int i = 0; i < pixels.Length; i += 4)
            {
                if (pixels[i + 3] < 128) continue;
                int r = pixels[i + 2], g = pixels[i + 1], b = pixels[i];
                int max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
                int key = (r >> 5) * 64 + (g >> 5) * 8 + (b >> 5);
                var bin = bins.GetValueOrDefault(key);
                double weight = (0.18 + (max - min) / 255.0) * (max < 42 || min > 228 ? 0.2 : 1);
                bins[key] = (bin.Weight + weight, bin.Count + 1, bin.R + r, bin.G + g, bin.B + b);
            }
            if (bins.Count == 0) return null;
            var best = bins.Values.MaxBy(v => v.Weight);
            int Lift(int total) => Math.Clamp(32 + total / best.Count * 4 / 5, 0, 255);
            return $"#{Lift(best.R):X2}{Lift(best.G):X2}{Lift(best.B):X2}";
        }
        catch (Exception ex) { AppLog.Warn("Wallpaper colour: " + ex.Message); return null; }
    }

    private static void UpdateIconPalette(string? presetId, string? accent)
    {
        var current = DesktopSettingsStore.Current;
        if (current.AppIcons.WallpaperPresetId == presetId && current.AppIcons.WallpaperAccentHex == accent) return;
        var updated = current.Clone();
        updated.AppIcons.WallpaperPresetId = presetId;
        updated.AppIcons.WallpaperAccentHex = accent;
        DesktopSettingsStore.Save(updated);
    }

    // ------------------------------------------------------------------ slideshow

    private static System.Windows.Threading.DispatcherTimer? _timer;
    private static readonly Random Rng = new();
    private static DateTime _nextBingTry;

    public static bool SlideshowRunning => _timer?.IsEnabled == true;

    public static List<string> ImagesIn(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return new();
        try
        {
            return Directory.EnumerateFiles(folder)
                .Where(f => ImageExtensions.Contains(Path.GetExtension(f).ToLowerInvariant()))
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch { return new(); }
    }

    /// <summary>Starts (or restarts) the slideshow / daily Bing timer from the saved settings. Must run on the UI thread.</summary>
    public static void StartSlideshow()
    {
        var ss = PersonalizeStore.Data.Slideshow;
        StopSlideshow();
        if (!ss.Enabled && !ss.BingDaily) return;
        _nextBingTry = DateTime.MinValue;
        _timer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(30) };
        _timer.Tick += async (_, _) => await TickAsync();
        _timer.Start();
        _ = TickAsync();
    }

    public static void StopSlideshow()
    {
        if (_timer != null) { _timer.Stop(); _timer = null; }
    }

    /// <summary>Counted from the last change, not from start-up, so long intervals survive restarts and sleep.</summary>
    internal static bool SlideDue(SlideshowSettings ss, DateTime nowUtc) =>
        ss.LastSlideUtc is not { } last || last > nowUtc || nowUtc - last >= TimeSpan.FromMinutes(Math.Clamp(ss.IntervalMinutes, 1, 24 * 60)) - TimeSpan.FromSeconds(5);

    private static async Task TickAsync()
    {
        var ss = PersonalizeStore.Data.Slideshow;
        var activeTimer = _timer;
        try
        {
            if (ss.BingDaily)
            {
                string today = DateTime.Now.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
                if (ss.LastBingDate != today && DateTime.UtcNow >= _nextBingTry)
                {
                    _nextBingTry = DateTime.UtcNow.AddMinutes(20); // offline: try again later, not every tick
                    string file = await DownloadBingAsync();
                    if (activeTimer != _timer || !ss.BingDaily) return;
                    SetWallpaper(file, Enum.TryParse<WallpaperFit>(PersonalizeStore.Data.Applied.WallpaperStyle, out var f) ? f : WallpaperFit.Fill);
                    ss.LastBingDate = today;
                    PersonalizeStore.Save();
                }
                return;
            }
            if (ss.Enabled && SlideDue(ss, DateTime.UtcNow)) NextSlide();
        }
        catch (Exception ex) { AppLog.Warn("Wallpaper slideshow tick failed: " + ex.Message); }
    }

    public static void NextSlide()
    {
        var ss = PersonalizeStore.Data.Slideshow;
        var images = ImagesIn(ss.Folder);
        ss.LastSlideUtc = DateTime.UtcNow;
        if (images.Count == 0) { PersonalizeStore.Save(); return; }
        int current = images.FindIndex(i => i.Equals(PersonalizeStore.Data.Applied.WallpaperPath, StringComparison.OrdinalIgnoreCase));
        int start = ss.Shuffle && images.Count > 1 ? current + 1 + Rng.Next(images.Count - (current >= 0 ? 1 : 0)) : current + 1;
        var fit = Enum.TryParse<WallpaperFit>(PersonalizeStore.Data.Applied.WallpaperStyle, out var f) ? f : WallpaperFit.Fill;
        // One damaged picture must not stop the show: go on to the next one.
        for (int i = 0; i < Math.Min(images.Count, 5); i++)
            try { SetWallpaper(images[(start + i) % images.Count], fit); return; }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or NotSupportedException)
            { AppLog.Warn("Slideshow skipped a picture: " + ex.Message); }
        PersonalizeStore.Save();
    }

    // ------------------------------------------------------------------ Bing image of the day (opt-in)

    public const string BingApi = "https://www.bing.com/HPImageArchive.aspx?format=js&idx=0&n=1";

    internal static bool IsBing(string host) =>
        host.Equals("bing.com", StringComparison.OrdinalIgnoreCase) || host.EndsWith(".bing.com", StringComparison.OrdinalIgnoreCase);

    /// <summary>Downloads today's Bing image to %LocalAppData%\Shamsa\wallpapers (contacts bing.com). Returns the file path.</summary>
    public static async Task<string> DownloadBingAsync()
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30), MaxResponseContentBufferSize = 30 * 1024 * 1024 };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Negarkhaneh/1.0");
        string json = await http.GetStringAsync(BingApi);
        using var doc = JsonDocument.Parse(json);
        var img = doc.RootElement.GetProperty("images")[0];
        string rel = img.GetProperty("url").GetString() ?? throw new InvalidDataException("پاسخ بینگ نامعتبر است.");
        string date = img.TryGetProperty("startdate", out var sd) ? sd.GetString() ?? DateTime.Now.ToString("yyyyMMdd") : DateTime.Now.ToString("yyyyMMdd");
        if (date.Length != 8 || !date.All(char.IsAsciiDigit)) throw new InvalidDataException("پاسخ بینگ نامعتبر است."); // becomes a file name
        var uri = new Uri(new Uri("https://www.bing.com"), rel);
        if (uri.Scheme != Uri.UriSchemeHttps || !IsBing(uri.Host)) throw new InvalidDataException("آدرس تصویر بینگ نامعتبر است.");
        Directory.CreateDirectory(PersonalizeStore.WallpapersDir);
        string file = Path.Combine(PersonalizeStore.WallpapersDir, $"bing-{date}.jpg");
        if (!File.Exists(file))
        {
            byte[] bytes = await http.GetByteArrayAsync(uri);
            if (bytes.Length < 1024) throw new InvalidDataException("تصویر دریافتی خالی است.");
            await File.WriteAllBytesAsync(file + ".tmp", bytes);
            File.Move(file + ".tmp", file, overwrite: true);
        }
        return file;
    }

    // ------------------------------------------------------------------ lock screen (WinRT, per-user)

    /// <summary>Sets the lock screen image through Windows.System.UserProfile.LockScreen. Returns an error message or null.</summary>
    public static async Task<string?> SetLockScreenAsync(string path)
    {
        try
        {
            if (!File.Exists(path)) return "تصویر پیدا نشد.";
            var file = await Windows.Storage.StorageFile.GetFileFromPathAsync(path);
            await Windows.System.UserProfile.LockScreen.SetImageFileAsync(file);
            PersonalizeStore.Data.Applied.LockScreenImage = path;
            PersonalizeStore.Save();
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return "ویندوز اجازه تغییر صفحه قفل را به این برنامه نداد (ممکن است با سیاست سازمان یا نسخه ویندوز محدود شده باشد). از تنظیمات ویندوز ← شخصی‌سازی ← صفحه قفل اقدام کنید.";
        }
        catch (Exception ex)
        {
            AppLog.Warn("Lock screen: " + ex.Message);
            return "تغییر صفحه قفل ممکن نشد: " + ex.Message;
        }
    }

    // ------------------------------------------------------------------ dominant color

    /// <summary>A vivid representative color of an image (downscaled, weighted by saturation). Null if unreadable.</summary>
    public static Color? DominantColor(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
        try
        {
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.CacheOption = BitmapCacheOption.OnLoad;
            bi.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            bi.DecodePixelWidth = 64;
            bi.UriSource = new Uri(path);
            bi.EndInit();
            bi.Freeze();
            return DominantColor(bi);
        }
        catch { return null; }
    }

    public static Color? DominantColor(BitmapSource src)
    {
        var fmt = new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);
        int w = fmt.PixelWidth, h = fmt.PixelHeight, stride = w * 4;
        var px = new byte[stride * h];
        fmt.CopyPixels(px, stride, 0);
        // 12 hue buckets weighted by saturation*value
        var sumR = new double[12]; var sumG = new double[12]; var sumB = new double[12]; var weight = new double[12];
        for (int i = 0; i < px.Length; i += 4)
        {
            double b = px[i] / 255.0, g = px[i + 1] / 255.0, r = px[i + 2] / 255.0;
            double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
            double sat = max == 0 ? 0 : (max - min) / max;
            double wgt = sat * sat * max + 0.002;
            double hue;
            if (max == min) hue = 0;
            else if (max == r) hue = 60 * (((g - b) / (max - min) + 6) % 6);
            else if (max == g) hue = 60 * ((b - r) / (max - min) + 2);
            else hue = 60 * ((r - g) / (max - min) + 4);
            int k = Math.Clamp((int)(hue / 30), 0, 11);
            sumR[k] += r * wgt; sumG[k] += g * wgt; sumB[k] += b * wgt; weight[k] += wgt;
        }
        int best = Array.IndexOf(weight, weight.Max());
        if (weight[best] <= 0) return null;
        var c = Color.FromRgb((byte)(sumR[best] / weight[best] * 255), (byte)(sumG[best] / weight[best] * 255), (byte)(sumB[best] / weight[best] * 255));
        return AccentService.Normalize(c);
    }
}
