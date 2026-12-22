using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using StudioUi = Shamsa.Desktop.ControlCenter.StudioUi;
using Shamsa.Desktop.Shell;
using Shamsa.Services;

namespace Shamsa.Desktop.GameMode;

/// <summary>
/// «حالت بازی»: while a full-screen app (game, video) covers the desktop monitor, widgets stop their timers, the
/// living / weather wallpaper is removed and the dock skips its animations — everything resumes right after.
/// Other parts read <see cref="Active"/> / <see cref="Paused"/> and listen to <see cref="Changed"/>.
/// </summary>
public sealed class GameModeModule : IDesktopModule
{
    private DispatcherTimer? _timer;
    private DesktopSettings _s = new();
    private int _onTicks, _offTicks;

    /// <summary>True while a full-screen app runs and game mode is on.</summary>
    public static bool Active { get; private set; }

    /// <summary>Raised on the UI thread when <see cref="Active"/> flips.</summary>
    public static event Action<bool>? Changed;

    /// <summary>Tests can force the state (and the event).</summary>
    internal static void SetActiveForTest(bool on) => Set(on);

    /// <summary>Whether one part ("widgets", "wallpaper", "dock") should rest now.</summary>
    public static bool Paused(string part)
    {
        if (!Active) return false;
        var g = DesktopSettingsStore.Current.GameMode;
        return part switch
        {
            "widgets" => g.PauseWidgets,
            "wallpaper" => g.PauseWallpaper,
            "dock" => g.PauseDockAnimations,
            _ => false,
        };
    }

    /// <summary>
    /// Debounce: full-screen must hold for two polls (≈3 s) before game mode starts, and be gone for two polls before it ends,
    /// so alt-tabbing or a video's short window change doesn't flicker everything. Returns the new state.
    /// </summary>
    internal static bool Debounce(bool current, bool fullscreen, ref int onTicks, ref int offTicks, int needed = 2)
    {
        if (fullscreen) { offTicks = 0; onTicks++; return current || onTicks >= needed; }
        onTicks = 0; offTicks++;
        return current && offTicks < needed;
    }

    public string Id => "gamemode";
    public string DisplayName => "حالت بازی";
    public bool IsRunning => _timer != null;

    public void Apply(DesktopSettings settings)
    {
        _s = settings;
        if (!settings.GameMode.Enabled || !(settings.Enabled || settings.Widgets.Enabled || settings.AnimateWallpaper || settings.WeatherWallpaper.Enabled)) { Stop(); return; }
        if (_timer != null) return;
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(1500) };
        _timer.Tick += (_, _) => Tick();
        _timer.Start();
    }

    public void Stop()
    {
        _timer?.Stop();
        _timer = null;
        _onTicks = _offTicks = 0;
        if (Active) Set(false);
    }

    public Window? CreatePreviewWindow(DesktopSettings settings) => null;

    private void Tick()
    {
        try
        {
            bool fs = ShellInterop.IsFullscreenAppActive(DesktopDisplay.Monitor(_s));
            bool next = Debounce(Active, fs, ref _onTicks, ref _offTicks);
            if (next == Active) return;
            Set(next);
            if (!next && _s.GameMode.Notify)
                Smart.Modes.SmartToast.Show("حالت بازی تمام شد", "ویجت‌ها، پس‌زمینهٔ زنده و انیمیشن‌های داک دوباره روشن شدند.", "", seconds: 5);
        }
        catch (Exception ex) { AppLog.Warn("Game mode: " + ex.Message); }
    }

    private static void Set(bool on)
    {
        Active = on;
        AppLog.Info("Game mode " + (on ? "on" : "off"));
        try { Changed?.Invoke(on); } catch (Exception ex) { AppLog.Warn("Game mode listeners: " + ex.Message); }
    }

    /// <summary>
    /// Ties a timer to its element and to game mode: runs while the element is loaded and the widgets are not paused.
    /// Replaces the usual Loaded/Unloaded start/stop pair.
    /// </summary>
    public static void BindTimer(FrameworkElement owner, DispatcherTimer timer, Func<bool>? shouldRun = null, Action? onResume = null)
    {
        void Sync()
        {
            bool run = owner.IsLoaded && !Paused("widgets") && (shouldRun?.Invoke() ?? true);
            if (run && !timer.IsEnabled) { timer.Start(); onResume?.Invoke(); }
            else if (!run && timer.IsEnabled) timer.Stop();
        }
        void OnChanged(bool _) => owner.Dispatcher.BeginInvoke(Sync);
        owner.Loaded += (_, _) => { Changed -= OnChanged; Changed += OnChanged; Sync(); };
        owner.Unloaded += (_, _) => { Changed -= OnChanged; timer.Stop(); };
    }

    // ------------------------------------------------------------------ studio page

    public static UIElement BuildStudioPage(DesktopSettings s, Action changed)
    {
        var page = new StackPanel();
        var g = s.GameMode;
        var card = StudioUi.Card(page, "حالت بازی", "وقتی بازی یا ویدیویی تمام‌صفحه اجرا می‌شود، نگارخانه کارهای پس‌زمینه را متوقف می‌کند تا پردازنده و کارت گرافیک کاملاً در اختیار آن باشد؛ پس از بستن یا کوچک کردن آن، همه چیز خودکار ادامه پیدا می‌کند.");
        var body = StudioUi.Body(card);
        body.Children.Add(StudioUi.Toggle("حالت بازی خودکار روشن باشد", null, g.Enabled, v => g.Enabled = v, changed));
        body.Children.Add(StudioUi.Toggle("توقف ساعت‌ها و به‌روزرسانی ویجت‌ها", "تقویم، اوقات شرعی، آب‌وهوا، ساعت‌ها و شعر روز", g.PauseWidgets, v => g.PauseWidgets = v, changed));
        body.Children.Add(StudioUi.Toggle("برداشتن پس‌زمینهٔ زنده و آب‌وهوای متحرک", null, g.PauseWallpaper, v => g.PauseWallpaper = v, changed));
        body.Children.Add(StudioUi.Toggle("بدون انیمیشن در داک", "بزرگ‌نمایی و پرش آیکون‌ها", g.PauseDockAnimations, v => g.PauseDockAnimations = v, changed));
        body.Children.Add(StudioUi.Toggle("اعلان کوتاه هنگام پایان حالت بازی", null, g.Notify, v => g.Notify = v, changed));
        var state = StudioUi.Muted("");
        void Update() => state.Text = Active ? "● حالت بازی اکنون فعال است." : "○ اکنون برنامهٔ تمام‌صفحه‌ای در جلو نیست.";
        Update();
        void OnChanged(bool _) => state.Dispatcher.BeginInvoke(Update);
        state.Loaded += (_, _) => Changed += OnChanged;
        state.Unloaded += (_, _) => Changed -= OnChanged;
        body.Children.Add(state);
        body.Children.Add(StudioUi.Muted("تشخیص تمام‌صفحه همان روشی است که ویندوز برای «مزاحم نشوید» به کار می‌برد؛ نوار بالا و داک هم در این حالت کنار می‌روند."));
        return page;
    }
}
