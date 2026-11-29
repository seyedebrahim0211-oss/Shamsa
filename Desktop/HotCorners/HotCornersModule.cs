using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Shamsa.Desktop.ControlCenter;
using Shamsa.Desktop.Shell;
using Shamsa.Services;

namespace Shamsa.Desktop.HotCorners;

/// <summary>
/// Hot corners: resting the pointer in a corner of the desktop monitor runs an action (all windows, desktop,
/// launcher, control center). Nothing is hooked: the cursor position is polled, and the action fires once per
/// visit after a short dwell, never while a mouse button is held (dragging) or a full-screen game/video runs.
/// </summary>
public sealed class HotCornersModule : IDesktopModule
{
    public static readonly (string Id, string Label)[] Actions =
    {
        ("none", "هیچ"),
        ("taskview", "نمایش همهٔ پنجره‌ها"),
        ("desktop", "نمایش دسکتاپ"),
        ("launcher", "جستجوی سریع (لانچر)"),
        ("controlcenter", "مرکز کنترل"),
        ("lock", "قفل کردن رایانه"),
    };

    private DispatcherTimer? _timer;
    private DesktopSettings _s = new();
    private string? _corner;          // corner the pointer is in right now
    private DateTime _enteredAt;
    private bool _fired;

    public string Id => "hotcorners";
    public string DisplayName => "گوشه‌های فعال";
    public bool IsRunning => _timer != null;

    public void Apply(DesktopSettings settings)
    {
        _s = settings;
        var h = settings.HotCorners;
        bool any = new[] { h.TopLeft, h.TopRight, h.BottomLeft, h.BottomRight }.Any(a => a is not (null or "none"));
        if (!settings.Enabled || !h.Enabled || !any) { Stop(); return; }
        if (_timer != null) return;
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(60) };
        _timer.Tick += (_, _) => Tick();
        _timer.Start();
    }

    public void Stop()
    {
        _timer?.Stop();
        _timer = null;
        _corner = null;
    }

    public Window? CreatePreviewWindow(DesktopSettings settings) => null;

    /// <summary>Which corner (tl, tr, bl, br) a point is in, within <paramref name="tolerance"/> pixels; null when none.</summary>
    public static string? CornerAt(Rect monitorPx, double x, double y, double tolerance = 2)
    {
        if (monitorPx.IsEmpty || x < monitorPx.Left || x >= monitorPx.Right || y < monitorPx.Top || y >= monitorPx.Bottom) return null;
        bool left = x <= monitorPx.Left + tolerance, right = x >= monitorPx.Right - 1 - tolerance;
        bool top = y <= monitorPx.Top + tolerance, bottom = y >= monitorPx.Bottom - 1 - tolerance;
        if (top && left) return "tl";
        if (top && right) return "tr";
        if (bottom && left) return "bl";
        if (bottom && right) return "br";
        return null;
    }

    private string ActionFor(string corner) => corner switch
    {
        "tl" => _s.HotCorners.TopLeft,
        "tr" => _s.HotCorners.TopRight,
        "bl" => _s.HotCorners.BottomLeft,
        _ => _s.HotCorners.BottomRight,
    } ?? "none";

    private void Tick()
    {
        try
        {
            NativeMethods.GetCursorPos(out var cp);
            var (mon, _) = ShellInterop.GetMonitorRects(DesktopDisplay.Monitor(_s));
            string? corner = CornerAt(mon, cp.X, cp.Y);
            if (corner == null)
            {
                // leave the corner (with some slack) before the same corner can fire again
                if (_corner != null && !NearCorner(mon, cp.X, cp.Y, 40)) { _corner = null; _fired = false; }
                return;
            }
            if (corner != _corner) { _corner = corner; _enteredAt = DateTime.UtcNow; _fired = false; return; }
            if (_fired || DateTime.UtcNow - _enteredAt < TimeSpan.FromMilliseconds(Math.Clamp(_s.HotCorners.DelayMs, 0, 1500))) return;
            if ((GetAsyncKeyState(0x01) & 0x8000) != 0 || (GetAsyncKeyState(0x02) & 0x8000) != 0) return; // dragging
            if (ShellInterop.IsFullscreenAppActive(DesktopDisplay.Monitor(_s))) return;              // game / video
            _fired = true;
            Run(ActionFor(corner));
        }
        catch (Exception ex) { AppLog.Warn("Hot corner: " + ex.Message); }
    }

    private bool NearCorner(Rect mon, double x, double y, double slack) =>
        (x <= mon.Left + slack || x >= mon.Right - 1 - slack) && (y <= mon.Top + slack || y >= mon.Bottom - 1 - slack);

    /// <summary>Runs one corner action (also used by the studio's «امتحان» buttons).</summary>
    public static void Run(string action)
    {
        switch (action)
        {
            case "taskview": Chord(VK_LWIN, VK_TAB); break;   // Windows' own Task View: every window as a card
            case "desktop": Chord(VK_LWIN, 0x44); break;      // Win+D
            case "launcher": DesktopEvents.RequestLauncher(); break;
            case "controlcenter": DesktopEvents.RequestControlCenter(); break;
            case "lock": LockWorkStation(); break;
        }
    }

    private const byte VK_LWIN = 0x5B, VK_TAB = 0x09;
    private const uint KEYEVENTF_KEYUP = 0x0002;

    private static void Chord(byte modifier, byte key)
    {
        keybd_event(modifier, 0, 0, UIntPtr.Zero);
        keybd_event(key, 0, 0, UIntPtr.Zero);
        keybd_event(key, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
        keybd_event(modifier, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
    }

    [DllImport("user32.dll")] private static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vk);
    [DllImport("user32.dll")] private static extern bool LockWorkStation();

    // ------------------------------------------------------------------ studio page

    public static UIElement BuildStudioPage(DesktopSettings s, Action changed)
    {
        var page = new StackPanel();
        var h = s.HotCorners;
        var card = StudioUi.Card(page, "گوشه‌های فعال", "نشانگر را لحظه‌ای در گوشهٔ صفحه نگه دار تا کار انتخابی انجام شود. هنگام کشیدن پنجره یا در بازی و ویدیوی تمام‌صفحه کاری انجام نمی‌شود.");
        var body = StudioUi.Body(card);
        body.Children.Add(StudioUi.Toggle("گوشه‌های فعال روشن باشد", null, h.Enabled, v => h.Enabled = v, changed));

        // a little screen diagram with the four corners
        var grid = new Grid { Margin = new Thickness(0, 8, 0, 8), FlowDirection = FlowDirection.LeftToRight };
        grid.ColumnDefinitions.Add(new ColumnDefinition()); grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) }); grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.RowDefinitions.Add(new RowDefinition()); grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(12) }); grid.RowDefinitions.Add(new RowDefinition());
        void Corner(int row, int col, string title, Func<string> get, Action<string> set)
        {
            var box = new StackPanel { FlowDirection = FlowDirection.RightToLeft };
            box.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, Foreground = DesktopTheme.TextBrush, Margin = new Thickness(0, 0, 0, 4) });
            var opts = Actions.Select(a => (a.Id, a.Label)).ToArray();
            var combo = StudioUi.Combo(opts, get(), set, changed);
            var row2 = new DockPanel();
            var test = StudioUi.Button("امتحان", () => Run(get()));
            test.Margin = new Thickness(6, 0, 0, 0);
            DockPanel.SetDock(test, System.Windows.Controls.Dock.Left);
            row2.Children.Add(test); row2.Children.Add(combo);
            box.Children.Add(row2);
            var b = new Border { Child = box, Padding = new Thickness(12), CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1) };
            b.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
            Grid.SetRow(b, row); Grid.SetColumn(b, col);
            grid.Children.Add(b);
        }
        Corner(0, 0, "↖ بالا چپ", () => h.TopLeft, v => h.TopLeft = v);
        Corner(0, 2, "↗ بالا راست", () => h.TopRight, v => h.TopRight = v);
        Corner(2, 0, "↙ پایین چپ", () => h.BottomLeft, v => h.BottomLeft = v);
        Corner(2, 2, "↘ پایین راست", () => h.BottomRight, v => h.BottomRight = v);
        body.Children.Add(grid);
        body.Children.Add(StudioUi.Labeled("مکث پیش از اجرا", StudioUi.Combo(new[] { ("0", "بی‌درنگ"), ("150", "کوتاه"), ("300", "معمولی"), ("600", "طولانی") },
            h.DelayMs <= 0 ? "0" : h.DelayMs <= 150 ? "150" : h.DelayMs <= 300 ? "300" : "600", v => h.DelayMs = int.Parse(v), changed)));
        body.Children.Add(StudioUi.Muted("«نمایش همهٔ پنجره‌ها» نمای Task View خود ویندوز را باز می‌کند: همهٔ پنجره‌ها به‌صورت کارت، با دسکتاپ‌های مجازی در بالای آن."));
        return page;
    }
}
