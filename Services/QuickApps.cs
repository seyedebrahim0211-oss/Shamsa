using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Shamsa.Desktop.Launcher;

namespace Shamsa.Services;

/// <summary>One entry of the app ring: a program, folder, address or a tool of Negarkhaneh ("negar:…").</summary>
public sealed class QuickApp
{
    public string Name { get; set; } = "";
    public string Target { get; set; } = "";
    public string? Args { get; set; }
    /// <summary>Emoji shown instead of the program's own icon.</summary>
    public string? Icon { get; set; }

    public QuickApp Clone() => (QuickApp)MemberwiseClone();
}

/// <summary>The rings shown when the radial-menu shortcut is pressed with nothing selected or under the pointer.</summary>
public static class QuickApps
{
    public const int PageSize = DonutMenuCatalog.MaxSlices, MaxApps = 32;
    public const string AddAction = "quick:add";

    /// <summary>Tools that live inside Negarkhaneh.</summary>
    public static readonly QuickApp[] Tools =
    {
        new() { Name = "اسکرین‌شات", Target = "negar:screenshot", Icon = "📸" },
        new() { Name = "ضبط صفحه", Target = "negar:record", Icon = "🎥" },
        new() { Name = "به گوشی", Target = "negar:phone", Icon = "📱" },
        new() { Name = "کم‌حجم‌ساز", Target = "negar:convert", Icon = "🗜" },
        new() { Name = "قفسه", Target = "negar:shelf", Icon = "🧺" },
        new() { Name = "پنل سریع", Target = "negar:panel", Icon = "⚡" },
        new() { Name = "نگارخانه", Target = "negar:hub", Icon = "🖼" },
        new() { Name = "قفل صفحه", Target = "negar:lock", Icon = "🔒" },
        new() { Name = "از گوشی", Target = "negar:receive", Icon = "📥" },
        new() { Name = "کاور ویدیو", Target = "negar:cover", Icon = "🎬" },
        new() { Name = "زیرنویس خودکار", Target = "negar:autosub", Icon = "🎙" },
        new() { Name = "دستور کار", Target = "negar:flow", Icon = "⚙" },
    };

    public static IReadOnlyList<QuickApp> Folders()
    {
        string Of(Environment.SpecialFolder f) => Environment.GetFolderPath(f);
        return new (string Name, string Target, string? Icon)[]
        {
            ("دانلودها", NativeMethods.GetDownloadsFolder(), null), ("دسکتاپ", Of(Environment.SpecialFolder.DesktopDirectory), null),
            ("اسناد", Of(Environment.SpecialFolder.MyDocuments), null), ("تصاویر", Of(Environment.SpecialFolder.MyPictures), null),
            ("ویدیوها", Of(Environment.SpecialFolder.MyVideos), null), ("موسیقی", Of(Environment.SpecialFolder.MyMusic), null),
            ("رایانه", "shell:MyComputerFolder", "💻"), ("سطل زباله", "shell:RecycleBinFolder", "🗑"),
        }.Where(f => f.Target.Length > 0).Select(f => new QuickApp { Name = f.Name, Target = f.Target, Icon = f.Icon }).ToList();
    }

    public static List<QuickApp> Defaults()
    {
        string sys = Environment.GetFolderPath(Environment.SpecialFolder.System), win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var list = new List<QuickApp> { new() { Name = "فایل‌ها", Target = Path.Combine(win, "explorer.exe") } };
        if (DefaultBrowser() is { } browser) list.Add(new() { Name = "مرورگر", Target = browser });
        list.Add(new() { Name = "ماشین‌حساب", Target = Path.Combine(sys, "calc.exe") });
        list.Add(new() { Name = "یادداشت", Target = Path.Combine(sys, "notepad.exe") });
        list.Add(new() { Name = "تنظیمات", Target = "ms-settings:" });
        list.Add(Tools[0].Clone());
        list.Add(Tools[2].Clone());
        return list;
    }

    /// <summary>The user's list, or the defaults until it is changed for the first time.</summary>
    public static List<QuickApp> Current() => SettingsService.Current.QuickApps ?? Defaults();

    public static void Save(IEnumerable<QuickApp>? apps) => SettingsService.Update(s => s.QuickApps = apps == null ? null : Clean(apps));

    internal static List<QuickApp> Clean(IEnumerable<QuickApp> apps) =>
        apps.Where(a => a != null && !string.IsNullOrWhiteSpace(a.Target)).Take(MaxApps).Select(a =>
        {
            var c = a.Clone();
            c.Name = string.IsNullOrWhiteSpace(c.Name) ? NameOf(c.Target) : c.Name.Trim();
            c.Icon = string.IsNullOrWhiteSpace(c.Icon) ? null : c.Icon.Trim();
            return c;
        }).ToList();

    public static string NameOf(string target)
    {
        if (target.StartsWith(KeySender.Prefix, StringComparison.Ordinal)) return target[KeySender.Prefix.Length..];
        if (Uri.TryCreate(target, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https") return uri!.Host.Replace("www.", "");
        string trimmed = target.TrimEnd('\\', '/');
        string name = Directory.Exists(target) ? Path.GetFileName(trimmed) : Path.GetFileNameWithoutExtension(trimmed);
        return string.IsNullOrEmpty(name) ? target : name;
    }

    /// <summary>One ring of the user's apps. The last ring with room ends with "+".</summary>
    public static DonutFace AppsFace(IReadOnlyList<QuickApp> apps, int page)
    {
        int pages = PageCount(apps.Count);
        page = Math.Clamp(page, 0, pages - 1);
        var items = apps.Skip(page * PageSize).Take(PageSize).Select((a, i) => Item(a, page * PageSize + i)).ToList();
        if (page == pages - 1 && items.Count < PageSize) items.Add(new DonutItem("＋", "افزودن", AddAction, "افزودن یا ویرایش برنامه‌ها"));
        return new DonutFace("برنامه‌ها", items);
    }

    public static int PageCount(int apps) => Math.Max(1, (apps + PageSize - 1) / PageSize);

    public static DonutFace Face(string title, IReadOnlyList<QuickApp> list) => new(title, list.Take(PageSize).Select(Item).ToList());

    private static DonutItem Item(QuickApp a, int index) => new(a.Icon ?? "", a.Name, "quick:" + index, a.Name);

    /// <summary>What the shell should draw for an entry, or null for an emoji-only one.</summary>
    public static string? IconSource(QuickApp a)
    {
        if (a.Icon != null || a.Target.StartsWith("negar:", StringComparison.Ordinal) || a.Target.StartsWith(KeySender.Prefix, StringComparison.Ordinal)) return null;
        if (a.Target.StartsWith("ms-settings:", StringComparison.OrdinalIgnoreCase)) return LauncherIndex.SettingsIconPath;
        if (a.Target.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return DefaultBrowser();
        return a.Target;
    }

    public static string FallbackIcon(QuickApp a) => a.Target.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? "🌐" : a.Target.StartsWith(KeySender.Prefix, StringComparison.Ordinal) ? "⌨" : Directory.Exists(a.Target) ? "📁" : "▣";

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int AssocQueryStringW(uint flags, int str, string assoc, string? extra, StringBuilder? result, ref uint length);

    /// <summary>Asked from Windows itself: where the choice is stored differs between Windows versions.</summary>
    private static string? DefaultBrowser()
    {
        uint length = 1024;
        var exe = new StringBuilder((int)length);
        return AssocQueryStringW(0, 2 /* ASSOCSTR_EXECUTABLE */, "https", "open", exe, ref length) == 0 && File.Exists(exe.ToString()) ? exe.ToString() : null;
    }

    /// <param name="window">The program that was in front when the ring opened; shortcuts are pressed there.</param>
    public static async void Run(QuickApp app, IntPtr window = default)
    {
        AppLog.Info("Quick app: " + app.Name);
        if (app.Target.StartsWith(KeySender.Prefix, StringComparison.Ordinal))
        {
            try { if (!await KeySender.SendAsync(app.Target[KeySender.Prefix.Length..], window)) Notifier.Show($"«{app.Name}» اجرا نشد؛ پنجرهٔ برنامه جلو نیامد."); }
            catch (Exception ex) { AppLog.Warn("Shortcut: " + ex.Message); }
            return;
        }
        try
        {
            switch (app.Target)
            {
                case "negar:screenshot": Recording.RecorderFeature.TakeScreenshot(); return;
                case "negar:record": Views.MainHubWindow.Opener?.Invoke("capture.recorder"); return;
                case "negar:phone": Views.PhoneWindow.Pick(); return;
                case "negar:autosub": Views.AutoSubtitleWindow.Pick(); return;
                case "negar:flow": Views.WorkflowPage.Open(); return;
                case "negar:cover": Views.VideoCoverWindow.Pick(); return;
                case "negar:receive": Views.PhoneWindow.Receive(); return;
                case "negar:convert": Views.MainHubWindow.Opener?.Invoke("files.convert"); return;
                case "negar:shelf": Views.QuickPanel.Shelf?.Invoke(); return;
                case "negar:panel": Views.QuickPanel.Open(); return;
                case "negar:hub": Views.MainHubWindow.Opener?.Invoke("home"); return;
                case "negar:lock": Process.Start(new ProcessStartInfo("rundll32.exe", "user32.dll,LockWorkStation") { UseShellExecute = true }); return;
            }
            if (Path.IsPathFullyQualified(app.Target) && !File.Exists(app.Target) && !Directory.Exists(app.Target))
            {
                Notifier.Show($"«{app.Name}» پیدا نشد؛ شاید جابه‌جا یا حذف شده باشد. از «منوی دایره‌ای» ویرایشش کن.");
                return;
            }
            var info = new ProcessStartInfo(app.Target) { UseShellExecute = true };
            if (!string.IsNullOrWhiteSpace(app.Args)) info.Arguments = app.Args;
            if (File.Exists(app.Target)) info.WorkingDirectory = Path.GetDirectoryName(app.Target)!;
            Process.Start(info)?.Dispose();
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223) { } // the user said no to the admin prompt
        catch (Exception ex)
        {
            AppLog.Warn($"Quick app {app.Name}: {ex.Message}");
            Notifier.Show($"«{app.Name}» باز نشد: {ex.Message}");
        }
    }
}
