using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Shamsa.Desktop.ControlCenter;
using Shamsa.Services;

namespace Shamsa.Desktop;

/// <summary>
/// Snapshots of the user's settings (desktop, personalisation, app, recorder, folder studio JSON files), taken
/// automatically before every update and on demand. The desktop settings restore live, with one click.
/// </summary>
public static class SettingsBackups
{
    public const int Keep = 12;
    private static readonly string[] Files = { "desktop.json", "personalize.json", "settings.json", "recorder.json", "folder-studio.json", "transfer.json" };

    public sealed record Snapshot(string Folder, DateTime CreatedLocal, string Reason);

    public static string Root(string? dataDir = null) => Path.Combine(dataDir ?? AppPaths.DataDir, "backups");

    /// <summary>Copies the settings files into a new dated folder and keeps the newest <see cref="Keep"/>. Never throws.</summary>
    public static Snapshot? Create(string reason, string? dataDir = null)
    {
        try
        {
            string data = dataDir ?? AppPaths.DataDir;
            string folder = Path.Combine(Root(data), DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture));
            Directory.CreateDirectory(folder);
            int copied = 0;
            foreach (var f in Files)
            {
                string src = Path.Combine(data, f);
                if (File.Exists(src)) { File.Copy(src, Path.Combine(folder, f), overwrite: true); copied++; }
            }
            File.WriteAllText(Path.Combine(folder, "reason.txt"), reason);
            Prune(data);
            AppLog.Info($"Settings backup ({copied} files): {reason}");
            return new Snapshot(folder, DateTime.Now, reason);
        }
        catch (Exception ex) { AppLog.Warn("Settings backup failed: " + ex.Message); return null; }
    }

    public static List<Snapshot> List(string? dataDir = null)
    {
        string root = Root(dataDir);
        if (!Directory.Exists(root)) return new();
        return Directory.GetDirectories(root)
            .Select(d => new Snapshot(d, Directory.GetCreationTime(d),
                File.Exists(Path.Combine(d, "reason.txt")) ? File.ReadAllText(Path.Combine(d, "reason.txt")) : ""))
            .OrderByDescending(s => Path.GetFileName(s.Folder), StringComparer.Ordinal)
            .ToList();
    }

    internal static void Prune(string? dataDir = null)
    {
        foreach (var old in List(dataDir).Skip(Keep))
            try { Directory.Delete(old.Folder, recursive: true); } catch { }
    }

    /// <summary>Puts a snapshot's desktop settings back and applies them right away (a backup of the current state is taken first).</summary>
    public static bool RestoreDesktop(Snapshot snap)
    {
        string src = Path.Combine(snap.Folder, "desktop.json");
        if (!File.Exists(src)) return false;
        Create("پیش از بازگردانی پشتیبان");
        File.Copy(src, DesktopSettingsStore.FilePath, overwrite: true);
        DesktopSettingsStore.Save(DesktopSettingsStore.Load());
        return true;
    }

    // ------------------------------------------------------------------ studio page

    public static UIElement BuildStudioPage(Action<string> status)
    {
        var page = new StackPanel();
        var card = StudioUi.Card(page, "پشتیبان تنظیمات", "پیش از هر به‌روزرسانی، از تنظیمات دسکتاپ، ظاهر و برنامه خودکار پشتیبان گرفته می‌شود. " + Keep + " پشتیبان آخر نگه داشته می‌شود.");
        var body = StudioUi.Body(card);
        var list = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        void Fill()
        {
            list.Children.Clear();
            var snaps = List();
            if (snaps.Count == 0) list.Children.Add(StudioUi.Muted("هنوز پشتیبانی گرفته نشده است."));
            foreach (var snap in snaps)
            {
                var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
                var restore = StudioUi.Button("بازگردانی", () =>
                {
                    if (MessageBox.Show("تنظیمات دسکتاپ به این پشتیبان برگردد؟ (از وضعیت فعلی هم پشتیبان گرفته می‌شود)", "نگارخانه",
                            MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
                    status(RestoreDesktop(snap) ? "تنظیمات دسکتاپ بازگردانی و اعمال شد ✓" : "این پشتیبان تنظیمات دسکتاپ ندارد.");
                    Fill();
                });
                DockPanel.SetDock(restore, System.Windows.Controls.Dock.Left);
                row.Children.Add(restore);
                var when = PersianStamp(snap.CreatedLocal);
                row.Children.Add(new TextBlock
                {
                    Text = string.IsNullOrWhiteSpace(snap.Reason) ? when : when + " — " + snap.Reason,
                    VerticalAlignment = VerticalAlignment.Center, Foreground = DesktopTheme.TextBrush, TextTrimming = TextTrimming.CharacterEllipsis
                });
                list.Children.Add(row);
            }
        }
        body.Children.Add(StudioUi.Button("پشتیبان‌گیری همین حالا", () => { status(Create("پشتیبان دستی") != null ? "پشتیبان گرفته شد ✓" : "پشتیبان‌گیری ممکن نشد."); Fill(); }, "AccentButton"));
        body.Children.Add(StudioUi.Button("باز کردن پوشهٔ پشتیبان‌ها", () =>
        {
            Directory.CreateDirectory(Root());
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo { FileName = Root(), UseShellExecute = true });
        }));
        body.Children.Add(list);
        Fill();
        return page;
    }

    private static string PersianStamp(DateTime t)
    {
        var pc = new PersianCalendar();
        return DesktopTheme.Digits($"{pc.GetYear(t)}/{pc.GetMonth(t):00}/{pc.GetDayOfMonth(t):00}  {t:HH:mm}", true);
    }
}
