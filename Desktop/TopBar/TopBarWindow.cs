using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Shamsa.Desktop.Shell;
using Shamsa.Services;

namespace Shamsa.Desktop.TopBar;

/// <summary>
/// One bar on one monitor. In live mode it is a topmost, never-activating tool window docked to the
/// screen edge (optionally reserving space as an AppBar); in preview mode it is an ordinary window.
/// </summary>
internal sealed class TopBarWindow : Window
{
    private const int WM_MOUSEACTIVATE = 0x0021, MA_NOACTIVATE = 3;

    private readonly TopBarView _view;
    private readonly bool _preview;
    private DesktopSettings _s;
    private bool _appBarRegistered;
    private uint _abEdge; private int _abPx;
    private readonly System.Windows.Threading.DispatcherTimer _maxWatch = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private readonly TranslateTransform _slide = new();
    private bool _coveredRaw, _covered; private DateTime _coveredChanged = DateTime.UtcNow;
    private bool _slidHidden; private DateTime? _edgeSince; private DateTime _lastInside = DateTime.UtcNow;
    // Watchdog: Windows can drop the AppBar silently (Explorer restart, display change, another bar leaving);
    // without it maximised windows slide under the bar.
    private readonly System.Windows.Threading.DispatcherTimer _guard = new() { Interval = TimeSpan.FromSeconds(4) };

    public IntPtr Monitor { get; }
    public event Action? DisplayChanged;

    public TopBarWindow(DesktopSettings settings, TopBarState state, IntPtr monitor, bool preview)
    {
        _s = settings;
        _preview = preview;
        Monitor = monitor;
        Title = preview ? "Shamsa — پیش‌نمایش نوار بالا" : "Shamsa Top Bar";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = preview;
        ShowActivated = preview;
        Topmost = !preview;
        FontFamily = DesktopTheme.Font;
        UseLayoutRounding = true;
        _view = new TopBarView(settings, state);
        Content = _view;
        if (preview)
        {
            Width = 1200;
            Height = settings.TopBar.Height;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
        else
        {
            Left = -32000; Top = -32000; Width = 10; Height = settings.TopBar.Height; // placed in SourceInitialized
            SourceInitialized += OnSourceInitialized;
        }
        _guard.Tick += (_, _) => GuardTick();
        // solid edge-to-edge bar while an app is maximised on this monitor
        _maxWatch.Tick += (_, _) => WatchTick();
        _view.RenderTransform = _slide;
        Closed += (_, _) => { _guard.Stop(); _maxWatch.Stop(); _view.Detach(); ReleaseAppBar(); };
        Closing += (_, _) => ReleaseAppBar();
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        NativeMethods.MakeToolWindowNoActivate(hwnd);
        HwndSource.FromHwnd(hwnd)?.AddHook(WndProc);
        Reposition();
        _guard.Start();
        _maxWatch.Start();
    }

    /// <summary>
    /// Solid strip while an app reaches the bar; with smart hide the bar slides out of the way so the app gets the
    /// whole screen, and comes back when the pointer rests on the screen edge (or stays while the pointer is on it).
    /// </summary>
    private void WatchTick()
    {
        bool raw = WindowTouchesBar();
        var tick = DateTime.UtcNow;
        if (raw != _coveredRaw) { _coveredRaw = raw; _coveredChanged = tick; }
        // debounce (see the dock): drags and maximise animations must not make the bar flicker
        if (_covered != raw && tick - _coveredChanged >= TimeSpan.FromMilliseconds(raw ? 450 : 250)) _covered = raw;
        bool covered = _covered;
        _view.SetMaximized(covered);
        if (!_s.TopBar.SmartHide || _preview) { if (_slidHidden) Slide(false); return; }
        if (!covered) { _edgeSince = null; if (_slidHidden) Slide(false); return; }

        NativeMethods.GetCursorPos(out var cp);
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero || !ShellInterop.GetWindowRect(hwnd, out var r)) return;
        bool bottom = string.Equals(_s.TopBar.Position, "Bottom", StringComparison.OrdinalIgnoreCase);
        bool inX = cp.X >= r.Left && cp.X < r.Right;
        bool atEdge = inX && (bottom ? cp.Y >= r.Bottom - 2 : cp.Y <= r.Top + 1);
        bool inside = inX && cp.Y >= r.Top && cp.Y < r.Bottom;
        var now = DateTime.UtcNow;
        if (_slidHidden)
        {
            if (!atEdge) { _edgeSince = null; return; }
            _edgeSince ??= now;
            if (now - _edgeSince.Value > TimeSpan.FromMilliseconds(220)) { Slide(false); _lastInside = now; }
        }
        else if (inside || _view.IsMouseOver) _lastInside = now;
        else if (now - _lastInside > TimeSpan.FromMilliseconds(650)) Slide(true);
    }

    private void Slide(bool hide)
    {
        _slidHidden = hide;
        _edgeSince = null;
        bool bottom = string.Equals(_s.TopBar.Position, "Bottom", StringComparison.OrdinalIgnoreCase);
        double to = hide ? (bottom ? 1 : -1) * (_s.TopBar.Height + 2) : 0;
        _slide.BeginAnimation(TranslateTransform.YProperty, new System.Windows.Media.Animation.DoubleAnimation(to, TimeSpan.FromMilliseconds(hide ? 240 : 160))
        {
            EasingFunction = new System.Windows.Media.Animation.CubicEase { EasingMode = hide ? System.Windows.Media.Animation.EasingMode.EaseIn : System.Windows.Media.Animation.EasingMode.EaseOut }
        });
    }

    /// <summary>The active app is maximised, or its edge reaches the bar (snapped / dragged up to it).</summary>
    private bool WindowTouchesBar()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero || Visibility != Visibility.Visible || !ShellInterop.GetWindowRect(hwnd, out var r)) return false;
        bool bottom = string.Equals(_s.TopBar.Position, "Bottom", StringComparison.OrdinalIgnoreCase);
        var zone = bottom ? new Rect(r.Left, r.Top - 10, r.Width, r.Height + 10) : new Rect(r.Left, r.Top, r.Width, r.Height + 10);
        return ShellInterop.IsAppWindowCovering(Monitor, zone);
    }

    private void GuardTick()
    {
        if (!_appBarRegistered || Visibility != Visibility.Visible) return;
        if (ShellInterop.IsSpaceReserved(Monitor, _abEdge, _abPx)) return;
        AppLog.Info("TopBar: AppBar reservation was lost — registering again");
        ShellInterop.ForgetAppBar(this);
        Reposition();
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled)
    {
        switch (msg)
        {
            case WM_MOUSEACTIVATE:
                handled = true;
                return new IntPtr(MA_NOACTIVATE);
            case TopBarNative.WM_DISPLAYCHANGE:
            case TopBarNative.WM_DPICHANGED:
            case TopBarNative.WM_SETTINGCHANGE when w.ToInt64() == 0x2F:
            case var m when m == ShellInterop.WM_TASKBARCREATED && m != 0:
                // Explorer restarted: every registration is gone
                ShellInterop.ForgetAppBar(this);
                DisplayChanged?.Invoke();
                break;
            case ShellInterop.AppBarCallback when w.ToInt64() == ShellInterop.AppBarPositionChanged:
                DisplayChanged?.Invoke();
                break;
        }
        return IntPtr.Zero;
    }

    public void ApplySettings(DesktopSettings settings)
    {
        _s = settings;
        _view.ApplySettings(settings);
        if (_preview) Height = settings.TopBar.Height;
        else Reposition();
    }

    /// <summary>Docks the window to its monitor edge (physical pixels), reserving space when asked.</summary>
    public void Reposition()
    {
        if (_preview) return;
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;
            var t = _s.TopBar;
            bool bottom = string.Equals(t.Position, "Bottom", StringComparison.OrdinalIgnoreCase);
            double scale = TopBarNative.MonitorScale(Monitor);
            int thickness = (int)Math.Round(t.Height * scale);
            var (mon, _) = ShellInterop.GetMonitorRects(Monitor);
            if (mon.IsEmpty) return;

            Rect rect;
            if (t.ReserveSpace)
            {
                _abEdge = bottom ? ShellInterop.ABE_BOTTOM : ShellInterop.ABE_TOP;
                // smart hide: only a 2px sliver is reserved — maximised apps get the whole screen and the bar slides away
                _abPx = t.SmartHide ? Math.Max(2, (int)Math.Round(2 * scale)) : thickness;
                rect = ShellInterop.RegisterAppBar(this, _abEdge, _abPx, Monitor);
                _appBarRegistered = true;
                if (t.SmartHide) rect = bottom ? new Rect(rect.Left, rect.Bottom - thickness, rect.Width, thickness) : new Rect(rect.Left, rect.Top, rect.Width, thickness);
            }
            else
            {
                ReleaseAppBar();
                var work = ShellInterop.GetMonitorRects(Monitor).Work;
                rect = DesktopBarLayout.Strip(work.IsEmpty ? mon : work, bottom ? "Bottom" : "Top", thickness);
            }
            TopBarNative.SetWindowPos(hwnd, TopBarNative.HWND_TOPMOST, (int)rect.Left, (int)rect.Top, (int)rect.Width, (int)rect.Height,
                TopBarNative.SWP_NOACTIVATE | TopBarNative.SWP_NOOWNERZORDER);
        }
        catch (Exception ex) { AppLog.Error("TopBar reposition failed", ex); }
    }

    private void ReleaseAppBar()
    {
        if (!_appBarRegistered) return;
        _appBarRegistered = false;
        try { ShellInterop.UnregisterAppBar(this); } catch (Exception ex) { AppLog.Warn("TopBar AppBar remove: " + ex.Message); }
    }

    /// <summary>Hide while a full-screen app runs (keeps the AppBar reservation so windows don't jump).</summary>
    public void SetSuppressed(bool suppressed)
    {
        var want = suppressed ? Visibility.Hidden : Visibility.Visible;
        if (Visibility == want) return;
        Visibility = want;
        if (!suppressed) Reposition(); // re-assert topmost position
    }
}
