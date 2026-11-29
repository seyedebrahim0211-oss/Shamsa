using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;
using StudioUi = Shamsa.Desktop.ControlCenter.StudioUi;
using Shamsa.Services;

namespace Shamsa.Desktop.Personalize;

/// <summary>
/// A theme from «تم‌های من» per Windows virtual desktop: when Task View switches to desktop N, its theme (look and,
/// optionally, wallpaper) is applied. The current desktop is read from Explorer's registry values (read-only).
/// </summary>
public sealed class VirtualDesktopThemesModule : IDesktopModule
{
    private DispatcherTimer? _timer;
    private DesktopSettings _s = new();
    private int _lastDesktop;
    private string? _lastTheme;

    public string Id => "vdesktopthemes";
    public string DisplayName => "تم دسکتاپ‌های مجازی";
    public bool IsRunning => _timer != null;

    public void Apply(DesktopSettings settings)
    {
        _s = settings;
        var v = settings.VirtualDesktops;
        if (!settings.Enabled || !v.Enabled || v.Assignments.Count == 0) { Stop(); return; }
        if (_timer != null) return;
        _lastDesktop = CurrentDesktop().Number;
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(700) };
        _timer.Tick += (_, _) => Tick();
        _timer.Start();
    }

    public void Stop()
    {
        _timer?.Stop();
        _timer = null;
        _lastTheme = null;
    }

    public Window? CreatePreviewWindow(DesktopSettings settings) => null;

    private void Tick()
    {
        try
        {
            int n = CurrentDesktop().Number;
            if (n == 0 || n == _lastDesktop) return;
            _lastDesktop = n;
            string? theme = ThemeFor(_s.VirtualDesktops, n);
            if (theme == null || string.Equals(theme, _lastTheme, StringComparison.OrdinalIgnoreCase)) return;
            _lastTheme = theme;
            var errors = MyThemes.Apply(theme, _s.VirtualDesktops.IncludeWallpaper);
            AppLog.Info($"Virtual desktop {n} → theme «{theme}»" + (errors.Count > 0 ? " with errors: " + string.Join(" | ", errors) : ""));
        }
        catch (Exception ex) { AppLog.Warn("Virtual desktop theme: " + ex.Message); }
    }

    /// <summary>The theme assigned to desktop <paramref name="number"/> (1-based), or null.</summary>
    public static string? ThemeFor(VirtualDesktopThemesSettings v, int number) =>
        v.Assignments.FirstOrDefault(a => a.Number == number)?.Theme is { Length: > 0 } t ? t : null;

    /// <summary>1-based index of the current virtual desktop and the number of desktops (0, 0 when unknown).</summary>
    public static (int Number, int Count) CurrentDesktop()
    {
        const string key = @"Software\Microsoft\Windows\CurrentVersion\Explorer\VirtualDesktops";
        try
        {
            byte[]? ids, current;
            using (var k = Registry.CurrentUser.OpenSubKey(key))
            {
                ids = k?.GetValue("VirtualDesktopIDs") as byte[];
                current = k?.GetValue("CurrentVirtualDesktop") as byte[];
            }
            if (current == null)
            {
                int session = System.Diagnostics.Process.GetCurrentProcess().SessionId;
                using var k = Registry.CurrentUser.OpenSubKey($@"Software\Microsoft\Windows\CurrentVersion\Explorer\SessionInfo\{session}\VirtualDesktops");
                current = k?.GetValue("CurrentVirtualDesktop") as byte[];
            }
            return IndexOf(ids, current);
        }
        catch { return (0, 0); }
    }

    /// <summary>Position (1-based) of the 16-byte <paramref name="current"/> GUID inside <paramref name="ids"/>.</summary>
    public static (int Number, int Count) IndexOf(byte[]? ids, byte[]? current)
    {
        if (ids == null || ids.Length < 16) return (current == null ? 0 : 1, 1);
        int count = ids.Length / 16;
        if (current is not { Length: 16 }) return (0, count);
        for (int i = 0; i < count; i++)
            if (ids.AsSpan(i * 16, 16).SequenceEqual(current)) return (i + 1, count);
        return (0, count);
    }

    // ------------------------------------------------------------------ studio page

    public static UIElement BuildStudioPage(DesktopSettings s, Action changed)
    {
        var page = new StackPanel();
        var v = s.VirtualDesktops;
        var card = StudioUi.Card(page, "تم جدا برای هر دسکتاپ مجازی", "برای کار، سرگرمی یا درس دسکتاپ جدا بساز (Win+Ctrl+D) و به هر کدام یکی از «تم‌های من» بده؛ با رفتن به آن دسکتاپ (Win+Ctrl+→) تم و تصویر زمینه‌اش خودکار اعمال می‌شود.");
        var body = StudioUi.Body(card);
        body.Children.Add(StudioUi.Toggle("تم خودکار با عوض شدن دسکتاپ مجازی", null, v.Enabled, x => v.Enabled = x, changed));
        body.Children.Add(StudioUi.Toggle("تصویر زمینه هم عوض شود", "ویندوز ۱۱ برای هر دسکتاپ تصویر جدا نگه می‌دارد", v.IncludeWallpaper, x => v.IncludeWallpaper = x, changed));
        var (cur, count) = CurrentDesktop();
        var names = MyThemes.Names().ToList();
        if (names.Count == 0)
            body.Children.Add(StudioUi.Muted("گالری «تم‌های من» خالی است؛ اول در صفحهٔ «تم‌های من» از ظاهر فعلی یک یا چند تم بساز."));
        int rows = Math.Max(Math.Max(count, 2), v.Assignments.Select(a => a.Number).DefaultIfEmpty(0).Max());
        var options = new[] { ("", "بدون تغییر") }.Concat(names.Select(n => (n, n))).ToArray();
        for (int i = 1; i <= Math.Min(rows, 9); i++)
        {
            int number = i;
            string label = DesktopTheme.Digits($"دسکتاپ {number}", true) + (number == cur ? " (فعلی)" : "");
            body.Children.Add(StudioUi.Labeled(label, StudioUi.Combo(options, ThemeFor(v, number) ?? "", t =>
            {
                v.Assignments.RemoveAll(a => a.Number == number);
                if (!string.IsNullOrEmpty(t)) v.Assignments.Add(new VirtualDesktopTheme { Number = number, Theme = t });
            }, changed)));
        }
        body.Children.Add(StudioUi.Muted(count > 0 ? DesktopTheme.Digits($"اکنون {count} دسکتاپ مجازی داری و روی دسکتاپ {cur} هستی.", true) : "دسکتاپ مجازی تشخیص داده نشد."));
        return page;
    }
}
