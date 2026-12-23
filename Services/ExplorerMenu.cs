using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Shamsa.Services;

/// <summary>
/// "Negarkhaneh" cascading menu in Explorer's right-click menu for video, audio, image and PDF files
/// (per-user, HKCU\Software\Classes\SystemFileAssociations). Each entry starts Shamsa with --action or
/// --trim; a running instance receives it and queues the work — several selected files become one job.
/// </summary>
public static class ExplorerMenu
{
    private const string VerbName = "Negarkhaneh";
    private const string Marker = "NegarMenuVersion";
    private const int MenuVersion = 3;

    public sealed record Entry(string Id, string Text, string Arguments);

    public static readonly string[] VideoExtensions = { ".mp4", ".mkv", ".mov", ".avi", ".webm", ".m4v", ".wmv", ".flv", ".3gp", ".ts", ".mts" };
    public static readonly string[] AudioExtensions = { ".mp3", ".m4a", ".wav", ".flac", ".ogg", ".opus", ".aac", ".wma" };
    public static readonly string[] ImageExtensions = { ".jpg", ".jpeg", ".png", ".webp", ".bmp", ".tif", ".tiff", ".heic", ".avif", ".gif" };
    public static readonly string[] PdfExtensions = { ".pdf" };

    public static IReadOnlyList<Entry> EntriesFor(string ext)
    {
        ext = ext.ToLowerInvariant();
        if (VideoExtensions.Contains(ext))
            return new Entry[]
            {
                new("01trim", "✂ برش ویدیو…", "--trim \"%1\""),
                new("02compress", "🗜 کم‌حجم (هوشمند)", "--action compress:smart \"%1\""),
                new("02flow", "⚙ دستور کار خودکار…", "--action flow \"%1\""),
                new("03v720", "📱 کم‌حجم ۷۲۰p", "--action compress:v720 \"%1\""),
                new("04eitaa", "🟠 آماده برای ایتا (زیر ۲۰ مگ)", "--action compress:eitaa \"%1\""),
                new("04split", "🔪 تقسیم به قسمت‌های زیر ۲۰ مگ", "--action split \"%1\""),
                new("04tg", "✈ آماده برای تلگرام", "--action compress:tg \"%1\""),
                new("05wa", "💬 واتس‌اپ (زیر ۱۶ مگ)", "--action compress:wa \"%1\""),
                new("06cover", "🎬 کاور ویدیو…", "--action cover \"%1\""),
                new("06story", "📲 استوری اینستاگرام ۹:۱۶", "--action compress:igstory \"%1\""),
                new("07mp4", "🎬 تبدیل به MP4", "--action mp4 \"%1\""),
                new("08mp3", "🎵 استخراج صدا (MP3)", "--action mp3 \"%1\""),
                new("09autosub", "🎙 زیرنویس خودکار فارسی…", "--action autosub \"%1\""),
                new("09sub", "💬 چسباندن زیرنویس هم‌نام", "--action subburn:std \"%1\""),
                new("10queue", "📋 صف کارها", "--queue")
            };
        if (AudioExtensions.Contains(ext))
            return new Entry[]
            {
                new("01trim", "✂ برش صدا…", "--trim \"%1\""),
                new("02compress", "🗜 کم‌حجم (هوشمند)", "--action compress:smart \"%1\""),
                new("02flow", "⚙ دستور کار خودکار…", "--action flow \"%1\""),
                new("03mp3", "🎵 تبدیل به MP3", "--action mp3 \"%1\""),
                new("04m4a", "🍏 تبدیل به M4A", "--action m4a \"%1\""),
                new("05norm", "🔊 یکسان‌سازی بلندی صدا", "--action normalize \"%1\""),
                new("10queue", "📋 صف کارها", "--queue")
            };
        if (ImageExtensions.Contains(ext))
            return new Entry[]
            {
                new("01compress", "🗜 کم‌حجم (هوشمند)", "--action compress:smart \"%1\""),
                new("01flow", "⚙ دستور کار خودکار…", "--action flow \"%1\""),
                new("02webp", "🌐 تبدیل به WEBP", "--action webp \"%1\""),
                new("03jpg", "📷 تبدیل به JPG", "--action jpg \"%1\""),
                new("04png", "🖼 تبدیل به PNG", "--action png \"%1\""),
                new("05post", "📲 پست اینستاگرام ۴:۵", "--action compress:igpost \"%1\""),
                new("06strip", "🛡 حذف EXIF و مکان", "--action strip \"%1\""),
                new("07ocr", "🔤 استخراج متن (OCR)", "--action ocr \"%1\""),
                new("10queue", "📋 صف کارها", "--queue")
            };
        if (PdfExtensions.Contains(ext))
            return new Entry[]
            {
                new("01compress", "🗜 کم‌حجم PDF", "--action compress:balanced \"%1\""),
                new("02images", "🖼 صفحه‌ها به عکس", "--action pdfimages \"%1\""),
                new("03split", "✂ جدا کردن صفحه‌ها", "--action pdfsplit \"%1\""),
                new("04ocr", "🔤 استخراج متن (OCR)", "--action ocr \"%1\""),
                new("10queue", "📋 صف کارها", "--queue")
            };
        return Array.Empty<Entry>();
    }

    public static IEnumerable<string> AllExtensions => VideoExtensions.Concat(AudioExtensions).Concat(ImageExtensions).Concat(PdfExtensions);

    /// <summary>Registers or removes the menu to match the setting; rewrites it when the exe moved or the menu changed.</summary>
    public static void Sync()
    {
        try
        {
            if (SettingsService.Current.ExplorerMenuEnabled) Register(Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "Shamsa.exe"));
            else RemoveAll();
        }
        catch (Exception ex) { AppLog.Warn("Explorer menu sync failed: " + ex.Message); }
    }

    public static void Register(string exePath)
    {
        bool changed = false;
        foreach (var ext in AllExtensions)
        {
            string keyPath = $@"Software\Classes\SystemFileAssociations\{ext}\shell\{VerbName}";
            using (var existing = Registry.CurrentUser.OpenSubKey(keyPath))
            {
                if (existing?.GetValue(Marker) is int v && v == MenuVersion
                    && string.Equals(existing.GetValue("Icon") as string, exePath + ",0", StringComparison.OrdinalIgnoreCase))
                    continue;
            }
            Registry.CurrentUser.DeleteSubKeyTree(keyPath, throwOnMissingSubKey: false);
            using var verb = Registry.CurrentUser.CreateSubKey(keyPath);
            verb.SetValue("MUIVerb", "نگارخانه");
            verb.SetValue("Icon", exePath + ",0");
            verb.SetValue("SubCommands", string.Empty);
            verb.SetValue(Marker, MenuVersion, RegistryValueKind.DWord);
            foreach (var e in EntriesFor(ext))
            {
                using var sub = verb.CreateSubKey($@"shell\{e.Id}");
                sub.SetValue("MUIVerb", e.Text);
                sub.SetValue("MultiSelectModel", "Document");
                if (e.Id == "10queue") sub.SetValue("CommandFlags", 0x20, RegistryValueKind.DWord); // separator before
                using var cmd = sub.CreateSubKey("command");
                cmd.SetValue(string.Empty, $"\"{exePath}\" {e.Arguments}");
            }
            changed = true;
        }
        if (changed) NotifyShell();
    }

    public static void RemoveAll()
    {
        bool changed = false;
        foreach (var ext in AllExtensions)
        {
            string keyPath = $@"Software\Classes\SystemFileAssociations\{ext}\shell\{VerbName}";
            using (var k = Registry.CurrentUser.OpenSubKey(keyPath)) { if (k == null) continue; }
            Registry.CurrentUser.DeleteSubKeyTree(keyPath, throwOnMissingSubKey: false);
            changed = true;
        }
        if (changed) NotifyShell();
    }

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);

    private static void NotifyShell()
    {
        try { SHChangeNotify(0x08000000 /* SHCNE_ASSOCCHANGED */, 0, IntPtr.Zero, IntPtr.Zero); } catch { }
    }
}
