using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Shamsa.Desktop.Shell;
using Shamsa.Services;

namespace Shamsa.Desktop.Personalize;

/// <summary>
/// An input-disabled child behind Explorer's icon view on the selected monitor: the wallpaper with a slow zoom
/// («پس‌زمینهٔ زنده») and/or animated weather («آب‌وهوای متحرک»). Removed while a full-screen app runs.
/// </summary>
internal sealed class LivingWallpaper
{
    private delegate bool EnumCallback(IntPtr hwnd, IntPtr param);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumCallback callback, IntPtr param);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string? title);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, System.Text.StringBuilder cls, int size);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern bool ScreenToClient(IntPtr window, ref System.Drawing.Point point);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int w, int h, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr SendMessageTimeout(IntPtr window, uint msg, IntPtr w, IntPtr l, uint flags, uint timeout, out IntPtr result);

    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(3) };
    private DesktopSettings? _settings;
    private HwndSource? _surface;
    private WeatherOverlay? _weather;
    private string? _path;
    private string _shape = "";
    private System.Drawing.Rectangle _bounds;
    private string? _lastError;
    private DateTime _weatherFetched = DateTime.MinValue;
    private string _weatherKind = "clear";
    private bool _fetching;

    /// <summary>Last weather shown on the wallpaper (for the studio).</summary>
    public static string? WeatherStatus { get; private set; }

    public bool IsRunning => _surface != null;
    public LivingWallpaper()
    {
        _timer.Tick += (_, _) => Update();
        WallpaperService.WallpaperChanged += () => { if (_timer.IsEnabled) Update(); };
        GameMode.GameModeModule.Changed += on => { if (_settings != null && _timer.IsEnabled) { if (on && GameMode.GameModeModule.Paused("wallpaper")) Remove(); else Update(); } };
    }

    private static bool Wanted(DesktopSettings s) => s.AnimateWallpaper || s.WeatherWallpaper.Enabled;

    public void Apply(DesktopSettings s)
    {
        _settings = s;
        if (!Wanted(s)) { Stop(); return; }
        _timer.Start(); Update();
    }
    public void Stop() { _timer.Stop(); Remove(); }
    private void Remove()
    {
        var old = _surface;
        _surface = null; _path = null; _weather = null;
        old?.Dispose();
    }

    private void Update()
    {
        try
        {
            var s = _settings!;
            // What Windows shows now, so a picture changed in Windows itself is never covered by an old one.
            string path = WallpaperService.CurrentWallpaper();
            if (string.IsNullOrEmpty(path) || WallpaperService.CurrentFit() != WallpaperFit.Fill ||
                !SystemParameters.ClientAreaAnimation || SystemParameters.HighContrast || !File.Exists(path) ||
                System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Offline ||
                GameMode.GameModeModule.Paused("wallpaper") ||
                ShellInterop.IsFullscreenAppActive(DesktopDisplay.Monitor(s)))
            { Remove(); return; }
            RefreshWeather(s);
            var bounds = DesktopDisplay.Target(s).Bounds;
            string shape = $"{s.AnimateWallpaper}|{s.WeatherWallpaper.Enabled}|{File.GetLastWriteTimeUtc(path).Ticks}";
            if (_surface != null && IsWindow(_surface.Handle) && _path == path && bounds == _bounds && shape == _shape)
            {
                _weather?.SetWeather(CurrentKind(s), s.WeatherWallpaper.Intensity / 100.0);
                return;
            }
            Remove();
            IntPtr parent = IntPtr.Zero, icons = IntPtr.Zero;
            // Windows 11 24H2+: Progman draws the wallpaper itself and its plain children stay invisible; asking it
            // for a WorkerW (0x052C, as every wallpaper engine does) gives a child layer that renders under the icons.
            IntPtr progman = FindWindowEx(IntPtr.Zero, IntPtr.Zero, "Progman", null);
            if (progman != IntPtr.Zero)
            {
                SendMessageTimeout(progman, 0x052C, new IntPtr(0xD), new IntPtr(1), 0x0002, 1000, out _);
                IntPtr worker = FindWindowEx(progman, IntPtr.Zero, "WorkerW", null);
                if (worker != IntPtr.Zero) { parent = worker; icons = IntPtr.Zero; }
            }
            if (parent == IntPtr.Zero)
                EnumWindows((window, _) =>
                {
                    var cls = new System.Text.StringBuilder(64);
                    GetClassName(window, cls, cls.Capacity);
                    if (cls.ToString() is not ("Progman" or "WorkerW")) return true;
                    icons = FindWindowEx(window, IntPtr.Zero, "SHELLDLL_DefView", null);
                    if (icons == IntPtr.Zero) return true;
                    parent = window; return false;
                }, IntPtr.Zero);
            if (parent == IntPtr.Zero) return;
            var origin = bounds.Location;
            if (!ScreenToClient(parent, ref origin)) return;
            var src = new BitmapImage();
            src.BeginInit(); src.CacheOption = BitmapCacheOption.OnLoad; src.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            src.DecodePixelWidth = Math.Min(4096, Math.Max(1280, bounds.Width)); src.UriSource = new Uri(path);
            src.EndInit(); src.Freeze();
            var zoom = new ScaleTransform(1.025, 1.025);
            var img = new Image { Source = src, Stretch = Stretch.UniformToFill, RenderTransformOrigin = new Point(.45, .54), RenderTransform = s.AnimateWallpaper ? zoom : Transform.Identity };
            var surface = new HwndSource(new HwndSourceParameters("Negarkhaneh wallpaper") {
                ParentWindow = parent, WindowStyle = 0x40000000 | 0x08000000, ExtendedWindowStyle = 0x08000020,
                PositionX = origin.X, PositionY = origin.Y, Width = bounds.Width, Height = bounds.Height
            });
            _surface = surface;
            var root = new Grid { ClipToBounds = true, Children = { img } };
            if (s.WeatherWallpaper.Enabled)
            {
                _weather = new WeatherOverlay();
                root.Children.Add(_weather);
                _weather.SetWeather(CurrentKind(s), s.WeatherWallpaper.Intensity / 100.0);
            }
            surface.RootVisual = root;
            if (!SetWindowPos(surface.Handle, icons, origin.X, origin.Y, bounds.Width, bounds.Height, 0x10 | 0x40))
            { Remove(); return; }
            if (s.AnimateWallpaper)
            {
                var motion = new DoubleAnimation(1.025, 1.075, TimeSpan.FromSeconds(18)) { AutoReverse = true,
                    RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase() };
                Timeline.SetDesiredFrameRate(motion, 20);
                zoom.BeginAnimation(ScaleTransform.ScaleXProperty, motion);
                zoom.BeginAnimation(ScaleTransform.ScaleYProperty, motion);
            }
            _path = path; _bounds = bounds; _shape = shape; _lastError = null;
        }
        catch (Exception ex)
        {
            Remove();
            if (_lastError != ex.Message) AppLog.Warn("Wallpaper motion: " + ex.Message);
            _lastError = ex.Message;
        }
    }

    private string CurrentKind(DesktopSettings s) => string.IsNullOrEmpty(s.WeatherWallpaper.Force) ? _weatherKind : s.WeatherWallpaper.Force;

    private async void RefreshWeather(DesktopSettings s)
    {
        if (!s.WeatherWallpaper.Enabled || !string.IsNullOrEmpty(s.WeatherWallpaper.Force))
        {
            if (s.WeatherWallpaper.Enabled) WeatherStatus = WeatherScene.Label(s.WeatherWallpaper.Force) + " (ثابت)";
            return;
        }
        if (_fetching || DateTime.UtcNow - _weatherFetched < TimeSpan.FromMinutes(25)) return;
        _fetching = true;
        try
        {
            var loc = Widgets.CityClock.Resolve(s.Widgets);
            var r = await Widgets.WeatherService.GetAsync(loc.Latitude, loc.Longitude, zone: Widgets.CityClock.PrayerZone(s.Widgets));
            _weatherFetched = r == null ? DateTime.UtcNow.AddMinutes(-20) : DateTime.UtcNow;
            if (r == null) { WeatherStatus = "دریافت آب‌وهوا ممکن نشد؛ دوباره تلاش می‌شود."; return; }
            _weatherKind = WeatherScene.KindFor(r.Code);
            WeatherStatus = $"{Widgets.WeatherService.Describe(r.Code).Name} در {Widgets.WidgetCityData.ShortName(loc.City)} → {WeatherScene.Label(_weatherKind)}";
            _weather?.SetWeather(CurrentKind(s), s.WeatherWallpaper.Intensity / 100.0);
        }
        catch (Exception ex) { AppLog.Warn("Weather wallpaper: " + ex.Message); }
        finally { _fetching = false; }
    }
}
