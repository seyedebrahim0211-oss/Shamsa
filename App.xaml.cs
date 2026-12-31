using System.Drawing.Drawing2D;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Shamsa.Services;
using Shamsa.Views;
using Forms = System.Windows.Forms;

namespace Shamsa;

public partial class App : Application
{
    private const string MutexName = @"Local\Shamsa.SingleInstance.v2";
    private const string ShowEventName = @"Local\Shamsa.ShowDashboard.v2";

    private Mutex? _singleInstanceMutex;
    private EventWaitHandle? _showEvent;

    private Forms.NotifyIcon? _trayIcon;
    private IntPtr _trayIconHandle;
    private string? _balloonRevealPath;

    private readonly ExplorerHoverService _hoverService = new();
    private readonly ConverterService _converterService = new();
    private readonly AutoOrganizeWatcher _autoOrganizer = new();
    private readonly WorkflowWatcher _workflowWatcher = new();
    private readonly GlobalHotkeyService _hotkeyService = new();
    private readonly StaWorker _hoverWorker = new("Shamsa.HoverSta");
    private bool _hotkeyPausedForRecording;

    private VideoPreviewWindow? _previewWindow;
    private FolderPreviewWindow? _folderWindow;
    private DispatcherTimer? _idleInstallTimer;
    private bool _installingUpdate;
    private bool _updateBalloon;
    private string? _announced;
    private DonutMenuWindow? _donutWindow;
    private DropShelfWindow? _shelfWindow;
    private ToolsDashboardWindow? _dashboardWindow;
    private MainHubWindow? _hub;
    private DispatcherTimer? _pollTimer;
    private DateTime _lastPollActivity = DateTime.Now;
    private System.Drawing.Point _lastPollCursor;
    private static readonly TimeSpan FastPoll = TimeSpan.FromMilliseconds(35);
    private static readonly TimeSpan IdlePoll = TimeSpan.FromMilliseconds(110);
    private DispatcherTimer? _updateTimer;

    // tray menu items kept for syncing with settings
    private Forms.ToolStripMenuItem? _menuPreview, _menuDonut, _menuAutoOrganize, _menuStartup;

    // hover state
    private System.Windows.Point _lastCursor;
    private DateTime _hoverStartTime = DateTime.Now;
    private DateTime _lastHoverQuery = DateTime.MinValue;
    private bool _hoverQueriedHere;
    private bool _isCheckingHover;
    private DateTime _hoverQueryStartedAt = DateTime.MinValue;
    private long _hoverQuerySeq;
    private HoverTarget? _activeHoverTarget;
    private DateTime _lastPreviewClosedAt = DateTime.MinValue;

    // Ctrl+Drag state
    private bool _wasLeftDown;
    private bool _wasTabDown;
    private System.Windows.Point _leftDownPos;
    private Task<bool>? _pressOnShellItem;
    private bool _donutOpenedThisDrag;
    private DateTime? _donutHideAt;

    private void Application_Startup(object sender, StartupEventArgs e)
    {
        // ---- single instance: a second launch just opens the dashboard of the running one
        // SHAMSA_DEV_INSTANCE lets a development build run beside the installed app (separate mutex/event).
        // The uninstaller runs "Shamsa.exe --unregister-shell" to remove the per-user Explorer menu.
        if (e.Args.Any(a => a.Equals("--unregister-shell", StringComparison.OrdinalIgnoreCase)))
        {
            try { ExplorerMenu.RemoveAll(); } catch { }
            Shutdown();
            return;
        }

        string devSuffix = AppPaths.DevSuffix;
        _singleInstanceMutex = new Mutex(true, MutexName + devSuffix, out bool isFirst);
        if (!isFirst)
        {
            // Explorer context-menu verbs start a second process: hand its arguments to the running instance.
            ForwardArgsToRunningInstance(e.Args);
            try { EventWaitHandle.OpenExisting(ShowEventName + devSuffix).Set(); } catch { }
            Shutdown();
            return;
        }

        RegisterGlobalExceptionHandlers();
        SettingsService.Load();
        ThemeService.Apply(SettingsService.Current);
        Shamsa.Desktop.DesktopFeature.ApplyFontEarly();
        AppLog.Info($"Shamsa starting (v{typeof(App).Assembly.GetName().Version}) args: {string.Join(' ', e.Args)}");

        var showEvent = _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName + devSuffix);
        var listener = new Thread(() =>
        {
            try
            {
                while (showEvent.WaitOne())
                    Dispatcher.BeginInvoke(ProcessForwardedArgs);
            }
            catch (ObjectDisposedException) { /* app is exiting */ }
        }) { IsBackground = true, Name = "Shamsa.ShowListener" };
        listener.Start();

        _previewWindow = new VideoPreviewWindow();
        _previewWindow.WarmUp();
        _folderWindow = new FolderPreviewWindow();

        _shelfWindow = new DropShelfWindow(_converterService);

        _donutWindow = new DonutMenuWindow(_converterService);
        _hotkeyService.HotkeyPressed += () => Dispatcher.BeginInvoke(OnDonutHotkeyPressed);
        _donutWindow.SendToShelfRequested += files => _shelfWindow.AddFiles(files);
        _donutWindow.BusyChanged += busy => SetTrayBusy(busy || JobQueue.IsBusy);
        JobQueue.Changed += () => Dispatcher.BeginInvoke(() => SetTrayBusy(JobQueue.IsBusy || (_donutWindow?.IsShowingProgress ?? false)));
        JobQueue.JobFinished += job =>
        {
            if (job.State == JobState.Cancelled || job.Result == null) return;
            string msg = job.Result.Message;
            if (job.CanRetry) msg += " — برای تلاش دوباره، «صف کارهای رسانه» را از منوی سینی باز کنید.";
            Notifier.Show(msg, job.Result.Outputs.FirstOrDefault());
        };
        if (devSuffix.Length == 0) _ = Task.Run(ExplorerMenu.Sync); // the menu belongs to the installed copy

        Notifier.Requested += (msg, path) => Dispatcher.BeginInvoke(() => ShowNotification(msg, path));
        SettingsService.Changed += () => Dispatcher.BeginInvoke(() =>
        {
            ThemeService.Apply(SettingsService.Current);
            ApplySettings();
        });

        _autoOrganizer.FileOrganized += (name, category, dest) =>
            Notifier.Show($"«{name}» به پوشه {category} منتقل شد.", dest);

        MainHubWindow.Opener = page => OpenHub(page);
        SetupTrayIcon();
        ApplySettings();
        InitializeFeatures();
        SmartHub.Init(()=>_hoverWorker.RunAsync(()=>_hoverService.GetTargetFilesForShortcut()));
        QuickPanel.Shelf = () => _shelfWindow?.ShowShelf();
        QuickPanel.StartReminders();

        // ۳۵ میلی‌ثانیه هنگام فعالیت موس/کیبورد برای واکنش آنی؛ پس از ۲ ثانیه سکون به ۱۱۰ میلی‌ثانیه می‌رود
        // (تأخیر پیش‌نمایش از لحظه توقف موس شمرده می‌شود و اولین حرکت دوباره حالت سریع را برمی‌گرداند).
        _pollTimer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = FastPoll };
        _pollTimer.Tick += PollTimer_Tick;
        _pollTimer.Start();

        // Network checks run asynchronously. Installation always needs user consent.
        _ = CheckForUpdatesInBackgroundAsync(initial: true);
        _updateTimer = new DispatcherTimer { Interval = TimeSpan.FromHours(6) };
        _updateTimer.Tick += (_, _) => _ = CheckForUpdatesInBackgroundAsync(initial: false);
        _updateTimer.Start();
        _idleInstallTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(2) };
        _idleInstallTimer.Tick += (_, _) => _ = TryIdleInstallAsync();
        _idleInstallTimer.Start();

        string? postUpdate = UpdateService.ConsumePostUpdateMessage();
        if (postUpdate != null)
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => ShowNotification(postUpdate));

        // The installer carries no media engines: offer them once; later they are asked for when an action needs them.
        var ffmpegCheck = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        ffmpegCheck.Tick += (_, _) =>
        {
            ffmpegCheck.Stop();
            try { FfmpegSetupWindow.ShowStartupCheckIfMissing(); }
            catch (Exception ex) { AppLog.Error("FFmpeg startup check failed", ex); }
        };
        ffmpegCheck.Start();

        RunSelfTestIfRequested(e.Args);
        if (HandleFeatureArgs(e.Args)) return;

        // Nearby transfer (LocalSend compatible): incoming requests open the transfer window; optional tray visibility.
        Shamsa.Services.Transfer.TransferHub.OpenWindow = Shamsa.Views.PhoneWindow.Receive;
        Shamsa.Services.Transfer.TransferHub.ApplyBackgroundSetting();

        bool silent = e.Args.Any(a => a.Equals("--tray", StringComparison.OrdinalIgnoreCase));
        string? tabArg = e.Args.FirstOrDefault(a => a.StartsWith("--tab=", StringComparison.OrdinalIgnoreCase));
        int? tab = tabArg != null && int.TryParse(tabArg[6..], out int t) ? t : null;
        if (tab.HasValue || e.Args.Any(a => a.Equals("--dashboard", StringComparison.OrdinalIgnoreCase)))
            OpenDashboard(tab);
        else if (!silent && !SettingsService.Current.HasSeenGuide)
        {
            SettingsService.Update(s => s.HasSeenGuide = true);
            OpenHub("home");
        }
        else if (!silent)
            ShowNotification("نگارخانه فعال شد! روی ویدیوها و تصاویر مکث کنید یا شورتکات منوی دایره‌ای را بزنید.");
    }

    private async Task CheckForUpdatesInBackgroundAsync(bool initial)
    {
        if (!SettingsService.Current.AutoCheckUpdates) return;
        if (initial) await Task.Delay(TimeSpan.FromSeconds(8));
        try
        {
            var release = await UpdateService.CheckAsync();
            if (release == null) return;
            if (release.Version.ToString(3) == SettingsService.Current.SkippedUpdateVersion) return;
            if (_announced != release.Tag)
            {
                ShowNotification($"نسخهٔ {release.Tag} نگارخانه آماده است. برای مشاهده و نصب کلیک کنید.");
                _updateBalloon = true;
                _announced = release.Tag;
            }
            if (SettingsService.Current.AutoDownloadUpdates)
            {
                try
                {
                    await UpdateService.DownloadVerifiedAsync(release);
                    ShowNotification(SettingsService.Current.AutoInstallWhenIdle
                        ? $"نسخه {release.Version} نگارخانه دریافت و تأیید شد؛ هنگام بیکاری سیستم خودکار نصب می‌شود."
                        : $"نسخه {release.Version} نگارخانه دریافت و تأیید شد. برای نصب با یک کلیک به تنظیمات › به‌روزرسانی بروید.");
                }
                catch (Exception ex)
                {
                    AppLog.Warn("Automatic update download failed: " + ex.Message);
                    ShowNotification($"نسخه {release.Version} منتشر شده؛ دانلود خودکار ناموفق بود. از تنظیمات بررسی کنید.");
                }
            }
            if (SettingsService.Current.AutoDownloadUpdates) _updateBalloon = true;
            _dashboardWindow?.RefreshUpdateStatus();
        }
        catch (Exception ex)
        {
            AppLog.Warn("Background update check: " + ex.Message);
        }
    }

    /// <summary>
    /// Smart update: once a verified installer is staged and the user opted in, install silently after
    /// 10 minutes without keyboard/mouse input — never while recording, converting or showing a menu.
    /// The installer relaunches Shamsa with --updated.
    /// </summary>
    private async Task TryIdleInstallAsync()
    {
        var s = SettingsService.Current;
        var release = UpdateService.Latest;
        if (_installingUpdate || !s.AutoInstallWhenIdle || release == null || !UpdateService.HasStagedDownload(release)) return;
        if (release.Version.ToString(3) == s.SkippedUpdateVersion) return;
        if (UpdateService.GetUserIdleTime() < TimeSpan.FromMinutes(10) || IsAppBusy()) return;
        _installingUpdate = true;
        try
        {
            string installer = UpdateService.StagedInstallerPath(release);
            await UpdateService.LaunchInstallerAsync(installer, release, silent: true);
            AppLog.Info($"Idle auto-install of {release.Version} started");
            Shutdown();
        }
        catch (Exception ex)
        {
            _installingUpdate = false;
            AppLog.Warn("Idle auto-install failed: " + ex.Message);
        }
    }

    private bool IsAppBusy() =>
        Windows.OfType<Window>().Any(w=>w is PhotoStudio or PhotoRestoreWindow or EventStudio) ||
        (_donutWindow?.IsShowingProgress ?? false) || (_donutWindow?.IsVisible ?? false) || FeatureBusy() || JobQueue.IsBusy;

    // ------------------------------------------------------------------ forwarded command lines (Explorer verbs)

    private static string IpcDir => Path.Combine(AppPaths.DataDir, "ipc");

    private static void ForwardArgsToRunningInstance(string[] args)
    {
        if (args.Length == 0) return;
        try
        {
            Directory.CreateDirectory(IpcDir);
            string file = Path.Combine(IpcDir, $"{DateTime.UtcNow.Ticks}-{Environment.ProcessId}.args");
            File.WriteAllLines(file + ".tmp", args);
            File.Move(file + ".tmp", file);
        }
        catch (Exception ex) { AppLog.Warn("Forwarding arguments failed: " + ex.Message); }
    }

    private void ProcessForwardedArgs()
    {
        bool handledAny = false;
        try
        {
            if (Directory.Exists(IpcDir))
            {
                foreach (var file in Directory.GetFiles(IpcDir, "*.args").OrderBy(f => f, StringComparer.Ordinal))
                {
                    string[] args = Array.Empty<string>();
                    try
                    {
                        if (DateTime.UtcNow - File.GetLastWriteTimeUtc(file) < TimeSpan.FromMinutes(2))
                            args = File.ReadAllLines(file);
                    }
                    catch { }
                    try { File.Delete(file); } catch { }
                    if (args.Length > 0 && HandleFeatureArgs(args)) handledAny = true;
                    else if (args.Length > 0) { HandleDashboardArgs(args); handledAny = true; }
                }
            }
        }
        catch (Exception ex) { AppLog.Warn("Reading forwarded arguments failed: " + ex.Message); }
        if (!handledAny) OpenDashboard();
    }

    private void HandleDashboardArgs(string[] args)
    {
        string? tabArg = args.FirstOrDefault(a => a.StartsWith("--tab=", StringComparison.OrdinalIgnoreCase));
        int? tab = tabArg != null && int.TryParse(tabArg[6..], out int t) ? t : null;
        if (args.Any(a => a.Equals("--tray", StringComparison.OrdinalIgnoreCase)) && tab == null) return;
        OpenDashboard(tab);
    }

    private void RunSelfTestIfRequested(string[] args)
    {
        string? arg = args.FirstOrDefault(a => a.StartsWith("--selftest=", StringComparison.OrdinalIgnoreCase));
        if (arg == null) return;
        string spec = arg["--selftest=".Length..];

        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            _pollTimer?.Stop();
            if (spec.StartsWith("preview:", StringComparison.OrdinalIgnoreCase))
            {
                string path = spec["preview:".Length..].Trim('"');
                var target = new HoverTarget(path, FileKinds.Of(path), new System.Windows.Point(300, 300), Rect.Empty);
                if (target.Kind == FileKind.Folder) _folderWindow?.ShowPreview(target);
                else _previewWindow?.ShowPreview(target);
            }
            else if (spec.Equals("launcher", StringComparison.OrdinalIgnoreCase))
                _donutWindow?.OpenLauncher(new System.Windows.Point(700, 450));
            else if (spec.Equals("donut", StringComparison.OrdinalIgnoreCase))
            {
                _donutWindow?.OpenAt(new System.Windows.Point(700, 450));
            }
            else if (spec.StartsWith("dashboard:", StringComparison.OrdinalIgnoreCase) && int.TryParse(spec[10..], out int dt))
                OpenDashboard(dt);
            else if (spec.StartsWith("window:", StringComparison.OrdinalIgnoreCase))
                HandleFeatureArgs(new[] { spec[7..] });
            else if (spec.StartsWith("hub:", StringComparison.OrdinalIgnoreCase))
                OpenHub(spec[4..]);
        };
        timer.Start();

        // --selftest-render=<file.png>: saves only Shamsa's own preview window (no screen capture) and exits.
        string? renderArg = args.FirstOrDefault(a => a.StartsWith("--selftest-render=", StringComparison.OrdinalIgnoreCase));
        if (renderArg == null) return;
        string outPng = renderArg["--selftest-render=".Length..].Trim('"');
        var renderTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5.5) };
        renderTimer.Tick += (_, _) =>
        {
            renderTimer.Stop();
            Window? w = (_folderWindow?.IsVisible ?? false) ? _folderWindow : (_previewWindow?.IsVisible ?? false) ? _previewWindow
                : Windows.OfType<Window>().Where(x => x.IsVisible && x.ActualWidth > 1 && x.ActualHeight > 1)
                    .OrderByDescending(x => x.ShowInTaskbar).ThenByDescending(x => x.ActualWidth * x.ActualHeight).FirstOrDefault();
            try
            {
                if (w?.Content is FrameworkElement root && root.ActualWidth > 0)
                {
                    var dpi = ScreenHelper.GetDpi(root);
                    var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(
                        (int)Math.Ceiling(root.ActualWidth * dpi.DpiScaleX), (int)Math.Ceiling(root.ActualHeight * dpi.DpiScaleY),
                        96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, System.Windows.Media.PixelFormats.Pbgra32);
                    var dv = new System.Windows.Media.DrawingVisual();
                    using (var dc = dv.RenderOpen())
                    {
                        dc.DrawRectangle(new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x10, 0x1A, 0x30)), null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
                        // The window mirrors RTL content itself; a VisualBrush of the root lacks that transform.
                        if (w.FlowDirection == FlowDirection.RightToLeft)
                            dc.PushTransform(new System.Windows.Media.MatrixTransform(-1, 0, 0, 1, root.ActualWidth, 0));
                        dc.DrawRectangle(new System.Windows.Media.VisualBrush(root), null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
                    }
                    rtb.Render(dv);
                    var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                    enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
                    using var fs = File.Create(outPng);
                    enc.Save(fs);
                    AppLog.Info($"Selftest render saved {root.ActualWidth}x{root.ActualHeight}");
                }
                else AppLog.Warn("Selftest render: no preview window visible");
            }
            catch (Exception ex) { AppLog.Error("Selftest render failed", ex); }
            Shutdown();
        };
        renderTimer.Start();
    }

    private void RegisterGlobalExceptionHandlers()
    {
        DispatcherUnhandledException += (_, args) =>
        {
            AppLog.Error("Unhandled UI exception", args.Exception);
            ShowNotification("خطای غیرمنتظره رخ داد و ثبت شد. برنامه به کار ادامه می‌دهد.");
            args.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            AppLog.Error("Fatal unhandled exception", args.ExceptionObject as Exception);
            // Never leave the user without a taskbar / with reserved AppBar space after a crash.
            Shamsa.Desktop.DesktopFeature.EmergencyRestore();
        };
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Shamsa.Desktop.DesktopFeature.EmergencyRestore();
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            AppLog.Error("Unobserved task exception", args.Exception);
            args.SetObserved();
        };
    }

    // ------------------------------------------------------------------ settings

    private void ApplySettings()
    {
        var s = SettingsService.Current;
        _hoverService.IncludeImages = s.PreviewImages;
        _hoverService.IncludeFolders = s.FolderPreviewEnabled;
        _hoverService.IncludeDocuments = s.PreviewDocuments;
        _previewWindow?.ApplySize();
        if (!s.HoverPreviewEnabled) HideHoverPreview(releaseFileNow: true);

        if (s.AutoOrganizeEnabled && Directory.Exists(s.AutoOrganizeFolder))
            _autoOrganizer.Start(s.AutoOrganizeFolder);
        else
            _autoOrganizer.Stop();
        _ = Task.Run(_workflowWatcher.Apply); // a folder on a sleeping drive must not hold up the window

        if (!_hotkeyPausedForRecording)
        {
            var donutBinding = new HotkeyBinding("donut.open", "منوی دایره‌ای", "باز کردن منو",
                s.DonutShortcutModifiers, s.DonutShortcutEnabled ? s.DonutShortcutKey : 0);
            if (s.DonutShortcutEnabled && s.DonutShortcutKey > 0)
                HotkeyRegistry.Report(donutBinding, _hotkeyService.Register(s.DonutShortcutModifiers, s.DonutShortcutKey));
            else
            {
                _hotkeyService.Unregister();
                HotkeyRegistry.Report(donutBinding, false);
            }
        }

        if (_menuPreview != null) _menuPreview.Checked = s.HoverPreviewEnabled;
        if (_menuDonut != null) _menuDonut.Checked = s.DonutEnabled;
        if (_menuAutoOrganize != null) _menuAutoOrganize.Checked = s.AutoOrganizeEnabled;
        if (_menuStartup != null) _menuStartup.Checked = StartupManager.IsEnabled();

        _dashboardWindow?.RefreshSettings();
    }

    // ------------------------------------------------------------------ tray

    private void ShowNotification(string message, string? revealPath = null)
    {
        if (_trayIcon == null) return;
        _updateBalloon = false;
        _balloonRevealPath = revealPath;
        string text = message.Length > 250 ? message[..247] + "..." : message;
        _trayIcon.ShowBalloonTip(3500, "نگارخانه", text, Forms.ToolTipIcon.Info);
    }

    private void SetTrayBusy(bool busy)
    {
        if (_trayIcon != null)
            _trayIcon.Text = busy ? "نگارخانه — در حال پردازش..." : "نگارخانه — دستیار هوشمند فایل";
    }

    private void SetupTrayIcon()
    {
        _trayIcon = new Forms.NotifyIcon
        {
            Icon = CreateTrayIcon(),
            Visible = true,
            Text = "نگارخانه — دستیار هوشمند فایل"
        };

        var menu = new Forms.ContextMenuStrip { RightToLeft = Forms.RightToLeft.Yes, ShowCheckMargin = true };
        var open = new Forms.ToolStripMenuItem("🖼 باز کردن نگارخانه", null, (_, _) => OpenHub("home")) { Font = new System.Drawing.Font(menu.Font, System.Drawing.FontStyle.Bold) };
        menu.Items.Add(open);
        // Short, grouped menu: the everyday actions on top, everything else in three sub-menus.
        menu.Items.Add("📸 اسکرین‌شات (Ctrl+Alt+S)", null, (_, _) => Shamsa.Recording.RecorderFeature.TakeScreenshot());
        menu.Items.Add("🎥 ضبط صفحه (Ctrl+Alt+R)", null, (_, _) => OpenHub("capture.recorder"));
        menu.Items.Add("📱 ارسال به گوشی", null, (_, _) => Shamsa.Views.PhoneWindow.Pick());
        var receive = menu.Items.Add("📥 دریافت از گوشی", null, (_, _) => Shamsa.Views.PhoneWindow.Receive());
        menu.Opening += (_, _) => receive.Text = "📥 دریافت از گوشی" + (Shamsa.Services.Transfer.TransferShortcut.Text is { } keys ? $" ({keys.Replace(" ", "")})" : "");
        menu.Items.Add("⚡ پنل سریع", null, (_, _) => QuickPanel.Open());
        menu.Items.Add(new Forms.ToolStripSeparator());

        var files = new Forms.ToolStripMenuItem("📁 فایل‌ها و رسانه");
        files.DropDownItems.Add("🔄 مبدل و کم‌حجم‌سازی", null, (_, _) => OpenHub("files.convert"));
        files.DropDownItems.Add("⚙ دستور کار خودکار", null, (_, _) => OpenHub("files.flows"));
        files.DropDownItems.Add("💧 واترمارک و ابزارهای رسانه", null, (_, _) => OpenHub("files.media"));
        files.DropDownItems.Add("📋 صف کارهای رسانه", null, (_, _) => Views.JobQueueWindow.ShowQueue());
        files.DropDownItems.Add("🗂 مرتب‌سازی Downloads الان", null, (_, _) => OrganizeDownloadsNow());
        files.DropDownItems.Add("🧺 قفسهٔ موقت", null, (_, _) => _shelfWindow?.ShowShelf());
        files.DropDownItems.Add("🎨 استودیو پوشه: آیکون و قفل", null, (_, _) => OpenHub("folders.studio"));
        menu.Items.Add(files);
        var desktop = new Forms.ToolStripMenuItem("🖥 دسکتاپ");
        AddFeatureTrayItems(desktop.DropDownItems);
        menu.Items.Add(desktop);
        var quick = new Forms.ToolStripMenuItem("🎚 روشن / خاموش");
        menu.Items.Add(quick);
        menu.Items.Add(new Forms.ToolStripSeparator());

        _menuPreview = AddToggle(quick.DropDownItems, "پیش‌نمایش ویدیو/تصویر کنار موس", v => SettingsService.Update(s => s.HoverPreviewEnabled = v));

        var sizeMenu = new Forms.ToolStripMenuItem("📐 اندازه پیش‌نمایش");
        foreach (var (label, px) in new[] { ("خیلی کوچک (180px)", 180), ("کوچک (250px)", 250), ("متوسط (320px)", 320), ("بزرگ (420px)", 420), ("خیلی بزرگ (520px)", 520) })
        {
            int targetPx = px;
            sizeMenu.DropDownItems.Add(label, null, (_, _) => SettingsService.Update(s =>
            {
                s.PreviewMaxSidePx = targetPx;
                s.PreviewSize = targetPx <= 260 ? 0 : targetPx >= 400 ? 2 : 1;
            }));
        }
        quick.DropDownItems.Add(sizeMenu);
        _menuDonut = AddToggle(quick.DropDownItems, "منوی دایره‌ای (Ctrl + کشیدن)", v => SettingsService.Update(s => s.DonutEnabled = v));
        _menuAutoOrganize = AddToggle(quick.DropDownItems, "مرتب‌سازی خودکار Downloads", v => SettingsService.Update(s => s.AutoOrganizeEnabled = v));
        _menuStartup = AddToggle(quick.DropDownItems, "اجرا با شروع ویندوز", v =>
        {
            StartupManager.SetEnabled(v);
            SettingsService.Save();
        });

        menu.Items.Add("⚙ تنظیمات و به‌روزرسانی", null, (_, _) => OpenHub("settings"));
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("⏻ خروج کامل از برنامه", null, (_, _) => Shutdown());

        _trayIcon.ContextMenuStrip = menu;
        _trayIcon.MouseClick += (_, args) =>
        {
            if (args.Button == Forms.MouseButtons.Left) OpenHub(null);
        };
        _trayIcon.BalloonTipClicked += (_, _) =>
        {
            if (_updateBalloon) { OpenHub("settings"); return; }
            if (!string.IsNullOrEmpty(_balloonRevealPath)) ShellActions.RevealInExplorer(_balloonRevealPath);
        };
    }

    private static Forms.ToolStripMenuItem AddToggle(Forms.ToolStripItemCollection items, string text, Action<bool> onChange)
    {
        var item = new Forms.ToolStripMenuItem(text) { CheckOnClick = true };
        item.Click += (_, _) => onChange(item.Checked);
        items.Add(item);
        return item;
    }

    private System.Drawing.Icon CreateTrayIcon()
    {
        try
        {
            var res = GetResourceStream(new Uri("pack://application:,,,/Shamsa;component/Assets/Shamsa.ico"));
            if (res != null)
            {
                using var stream = res.Stream;
                using var fullIcon = new System.Drawing.Icon(stream);
                return new System.Drawing.Icon(fullIcon, 32, 32);
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("Embedded Shamsa.ico load failed, using fallback: " + ex.Message);
        }

        try
        {
            using var bmp = new System.Drawing.Bitmap(32, 32);
            using (var g = System.Drawing.Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                var rect = new System.Drawing.Rectangle(1, 1, 30, 30);
                using var path = new GraphicsPath();
                int r = 9;
                path.AddArc(rect.X, rect.Y, r, r, 180, 90);
                path.AddArc(rect.Right - r, rect.Y, r, r, 270, 90);
                path.AddArc(rect.Right - r, rect.Bottom - r, r, r, 0, 90);
                path.AddArc(rect.X, rect.Bottom - r, r, r, 90, 90);
                path.CloseFigure();
                using var brush = new LinearGradientBrush(rect, System.Drawing.Color.FromArgb(20, 184, 166), System.Drawing.Color.FromArgb(15, 42, 82), 45f);
                g.FillPath(brush, path);
                using var goldPen = new System.Drawing.Pen(System.Drawing.Color.FromArgb(229, 184, 91), 1.6f);
                g.DrawPath(goldPen, path);
            }
            _trayIconHandle = bmp.GetHicon();
            return System.Drawing.Icon.FromHandle(_trayIconHandle);
        }
        catch
        {
            return System.Drawing.SystemIcons.Application;
        }
    }

    /// <summary>Legacy entry (--tab=N, forwarded launches): opens the matching hub page.</summary>
    private void OpenDashboard(int? tab = null) => OpenHub(tab.HasValue ? tab.Value.ToString() : null);

    /// <summary>
    /// Opens the «نگارخانه» main window (created on first use only) at <paramref name="page"/>;
    /// null keeps the page the user was on.
    /// </summary>
    private MainHubWindow OpenHub(string? page)
    {
        if (_hub == null)
        {
            _hub = new MainHubWindow(new HubActions
            {
                CreateDashboard = CreateDashboard,
                OpenShelf = () => _shelfWindow?.ShowShelf(),
                DemoDonut = () => _donutWindow?.ShowDemo(),
                OrganizeDownloadsNow = OrganizeDownloadsNow,
                ExitApp = Shutdown,
            });
            _hub.Closed += (_, _) =>
            {
                _hub = null;
                if (_dashboardWindow != null)
                {
                    _dashboardWindow = null;
                    _hotkeyPausedForRecording = false;
                    ApplySettings();
                }
            };
        }
        _hub.ShowPage(page ?? _hub.CurrentPageId);
        return _hub;
    }

    /// <summary>The (never shown) dashboard whose tabs and settings sections the hub hosts.</summary>
    private ToolsDashboardWindow CreateDashboard()
    {
        {
            _dashboardWindow = new ToolsDashboardWindow(_converterService, () => _hotkeyService.IsRegistered);
            _dashboardWindow.DemoDonutRequested += () => _donutWindow?.ShowDemo();
            _dashboardWindow.OpenShelfRequested += () => _shelfWindow?.ShowShelf();
            _dashboardWindow.ExitAppRequested += () => Shutdown();
            _dashboardWindow.DemoFolderPreviewRequested += folder => _folderWindow?.ShowDemo(folder);
            WireFeatureEvents(_dashboardWindow);
            _dashboardWindow.HotkeyRecordingChanged += paused =>
            {
                _hotkeyPausedForRecording = paused;
                if (paused) _hotkeyService.Unregister();
                else ApplySettings();
            };
        }
        return _dashboardWindow;
    }

    private async void OnDonutHotkeyPressed()
    {
        if (_donutWindow == null || _donutWindow.IsShowingProgress) return;

        HideHoverPreview(releaseFileNow: true);

        if (_donutWindow.IsVisible && (_donutWindow.IsShortcutMode || _donutWindow.IsLauncherMode))
        {
            _donutWindow.HideMenu();
            return;
        }

        var winPos = Forms.Cursor.Position;
        var cursorPos = new System.Windows.Point(winPos.X, winPos.Y);
        IntPtr front = NativeMethods.GetForegroundWindow(); // now: finding files takes a moment

        var files = await _hoverWorker.RunAsync(() => _hoverService.GetTargetFilesForShortcut());
        if (files == null || files.Length == 0)
        {
            if (SettingsService.Current.QuickAppsEnabled) { _donutWindow.OpenLauncher(cursorPos, front, ProgramRings.For(ProgramRings.ProcessOf(front))); return; }
            ShowNotification("ابتدا یک یا چند فایل را در File Explorer یا دسکتاپ انتخاب کنید (یا موس را روی فایل ببرید) و سپس شورتکات را بزنید.");
            return;
        }

        _donutWindow.OpenForFiles(files, cursorPos);
    }

    private async void OrganizeDownloadsNow()
    {
        try
        {
            string folder = NativeMethods.GetDownloadsFolder();
            var organizer = new SmartOrganizerService();
            var result = await Task.Run(() => organizer.Execute(organizer.BuildPlan(folder)));
            Notifier.Show(result.Summary, result.Done.Count > 0 ? folder : null);
        }
        catch (Exception ex)
        {
            AppLog.Error("Quick organize failed", ex);
        }
    }

    // ------------------------------------------------------------------ polling loop

    private void PollTimer_Tick(object? sender, EventArgs e)
    {
        try
        {
            PollOnce();
            AdaptPollInterval();
        }
        catch (Exception ex)
        {
            AppLog.Error("Poll tick failed", ex);
        }
    }

    /// <summary>
    /// Keeps the 35 ms tick only while something is happening (cursor moving, a button held, a preview,
    /// menu or hover query active). After 2 s of complete stillness the loop relaxes to 110 ms, which cuts
    /// idle wake-ups by ~70 %. Hover latency is unaffected: the hover delay starts when the cursor stops,
    /// and the first tick that sees movement switches straight back to the fast interval.
    /// </summary>
    private void AdaptPollInterval()
    {
        if (_pollTimer == null) return;
        var pos = Forms.Cursor.Position;
        bool busy = pos != _lastPollCursor || _wasLeftDown || _isCheckingHover || _activeHoverTarget != null
                    || (_donutWindow?.IsVisible ?? false) || NativeMethods.IsKeyDown(NativeMethods.VK_CONTROL);
        _lastPollCursor = pos;
        if (busy) _lastPollActivity = DateTime.Now;
        var want = DateTime.Now - _lastPollActivity > TimeSpan.FromSeconds(2) ? IdlePoll : FastPoll;
        if (_pollTimer.Interval != want) _pollTimer.Interval = want;
    }

    private void PollOnce()
    {
        var settings = SettingsService.Current;
        bool ctrlDown = NativeMethods.IsKeyDown(NativeMethods.VK_CONTROL);
        bool leftDown = NativeMethods.IsKeyDown(NativeMethods.VK_LBUTTON);
        bool rightDown = NativeMethods.IsKeyDown(NativeMethods.VK_RBUTTON);
        bool tabDown = NativeMethods.IsKeyDown(NativeMethods.VK_TAB);
        bool escDown = NativeMethods.IsKeyDown(NativeMethods.VK_ESCAPE);

        var winPos = Forms.Cursor.Position;
        var currentPos = new System.Windows.Point(winPos.X, winPos.Y);

        // ---- 1. Ctrl + Drag → donut menu
        if (leftDown && !_wasLeftDown)
        {
            _leftDownPos = currentPos;
            _donutOpenedThisDrag = false;
            _pressOnShellItem = settings.DonutEnabled
                ? _hoverWorker.RunAsync(() => ExplorerHoverService.IsShellItemAt(winPos.X, winPos.Y))
                : null;
        }
        _wasLeftDown = leftDown;

        if (leftDown)
        {
            // هنگام کلیک/کشیدن، فایل ویدیو را فوراً آزاد کن تا در انتقال/تغییرنام/حذف قفل نماند
            HideHoverPreview(releaseFileNow: true);
            _donutHideAt = null;

            if (_donutWindow != null && _donutWindow.IsVisible && !_donutWindow.IsShowingProgress && !_donutWindow.IsDemoMode && !_donutWindow.IsShortcutMode && !_donutWindow.IsLauncherMode)
            {
                if (tabDown && !_wasTabDown) _donutWindow.FlipFace();
                if (escDown) _donutWindow.HideMenu();
            }
            else if (!_donutOpenedThisDrag && ctrlDown && _donutWindow != null && !_donutWindow.IsShowingProgress && !_donutWindow.IsShortcutMode && !_donutWindow.IsLauncherMode
                     && Distance(currentPos, _leftDownPos) > 12
                     && _pressOnShellItem is { IsCompletedSuccessfully: true, Result: true })
            {
                _donutOpenedThisDrag = true;
                _donutWindow.OpenAt(currentPos);
            }

            _wasTabDown = tabDown;
            return;
        }
        _wasTabDown = tabDown;

        if (_donutWindow != null && _donutWindow.IsVisible && !_donutWindow.IsShowingProgress && !_donutWindow.IsDemoMode && !_donutWindow.IsShortcutMode && !_donutWindow.IsLauncherMode)
        {
            _donutHideAt ??= DateTime.Now.AddMilliseconds(250);
            if (DateTime.Now >= _donutHideAt)
            {
                _donutWindow.HideMenu();
                _donutHideAt = null;
            }
        }

        // ---- 2. Hover preview (فوق‌سریع، پایدار روی فایل، و ایمن هنگام ورود موس به روی پیش‌نمایش)
        if (!settings.HoverPreviewEnabled || _previewWindow == null || rightDown || (_donutWindow?.IsVisible ?? false))
        {
            HideHoverPreview(releaseFileNow: rightDown);
            return;
        }

        // Watchdog: اگر به هر دلیل یک کوئری UIAutomation بیش از ۹۰۰ میلی‌ثانیه طول کشید، قفل نشود
        if (_isCheckingHover && (DateTime.Now - _hoverQueryStartedAt).TotalMilliseconds > 900)
        {
            _isCheckingHover = false;
            _hoverQuerySeq++;
        }

        // اگر موس وارد خود پنجره پیش‌نمایش شد (مثلاً برای رفتن روی فایل‌های زیرش) -> فوراً پیش‌نمایش را ببند و آماده فایل زیرین شو!
        if ((_previewWindow.IsVisible || (_folderWindow?.IsVisible ?? false)) && NativeMethods.IsCursorOverOwnProcess(winPos.X, winPos.Y))
        {
            HideHoverPreview(releaseFileNow: false);
            _lastCursor = currentPos;
            _hoverStartTime = DateTime.Now;
            _hoverQueriedHere = false;
            return;
        }

        if (_activeHoverTarget != null)
        {
            var (surfaceNow, _, _) = NativeMethods.GetShellSurfaceAt(winPos.X, winPos.Y);
            bool overShell = surfaceNow != ShellSurfaceKind.None;
            bool insideSameFile = overShell && IsInsideTarget(_activeHoverTarget, currentPos, margin: 5);

            if (insideSameFile)
            {
                // موس هنوز روی همین فایل است → پیش‌نمایش کاملاً ثابت می‌ماند
                if (!_isCheckingHover && (DateTime.Now - _lastHoverQuery).TotalMilliseconds >= 1100)
                    _ = QueryHoverAsync(currentPos, isRecheck: true);
                return;
            }

            // موس از محدوده فایل خارج شد → فوراً پیش‌نمایش را ببند و تایمر را برای فایل جدید آماده کن
            HideHoverPreview(releaseFileNow: false);
            _lastCursor = currentPos;
            _hoverStartTime = DateTime.Now;
            _hoverQueriedHere = false;
            return;
        }

        // اگر موس اصلاً روی Explorer یا دسکتاپ نیست، هیچ کوئری سنگینی اجرا نکن
        var (underSurface, _, _) = NativeMethods.GetShellSurfaceAt(winPos.X, winPos.Y);
        if (underSurface == ShellSurfaceKind.None)
        {
            _lastCursor = currentPos;
            _hoverStartTime = DateTime.Now;
            _hoverQueriedHere = false;
            return;
        }

        if (Distance(currentPos, _lastCursor) > 10)
        {
            _lastCursor = currentPos;
            _hoverStartTime = DateTime.Now;
            _hoverQueriedHere = false;
            return;
        }

        // حالت مرور سریع (Chain-Hover): هنگام حرکت بین فایل‌ها تأخیر به ۴۰ میلی‌ثانیه کاهش می‌یابد
        double effectiveDelay = (DateTime.Now - _lastPreviewClosedAt).TotalMilliseconds < 1200
            ? Math.Min(settings.HoverDelayMs, 40)
            : settings.HoverDelayMs;

        if (_isCheckingHover || (DateTime.Now - _hoverStartTime).TotalMilliseconds < effectiveDelay)
            return;

        if (_hoverQueriedHere && (DateTime.Now - _lastHoverQuery).TotalMilliseconds < 600)
            return;

        _ = QueryHoverAsync(currentPos, isRecheck: false);
    }

    private static bool IsInsideTarget(HoverTarget target, System.Windows.Point pt, double margin)
    {
        if (!target.ItemBounds.IsEmpty && target.ItemBounds.Width > 0 && target.ItemBounds.Height > 0)
        {
            var r = target.ItemBounds;
            return pt.X >= r.Left - margin && pt.X <= r.Right + margin
                && pt.Y >= r.Top - margin && pt.Y <= r.Bottom + margin;
        }
        return Distance(pt, target.CursorPos) <= 32;
    }

    private async Task QueryHoverAsync(System.Windows.Point queriedAt, bool isRecheck)
    {
        long seq = ++_hoverQuerySeq;
        _isCheckingHover = true;
        _hoverQueriedHere = true;
        _hoverQueryStartedAt = DateTime.Now;
        _lastHoverQuery = DateTime.Now;
        try
        {
            var target = await _hoverWorker.RunAsync(() => _hoverService.GetHoveredFile());
            if (seq != _hoverQuerySeq) return; // کوئری جدیدتر آمده یا کنسل شده

            var nowWin = Forms.Cursor.Position;
            var nowPos = new System.Windows.Point(nowWin.X, nowWin.Y);

            if (_wasLeftDown || NativeMethods.IsKeyDown(NativeMethods.VK_RBUTTON)
                || !SettingsService.Current.HoverPreviewEnabled
                || (_donutWindow?.IsVisible ?? false))
            {
                HideHoverPreview(releaseFileNow: _wasLeftDown);
                return;
            }

            if (target != null && (IsInsideTarget(target, nowPos, margin: 10) || Distance(queriedAt, nowPos) <= 22))
            {
                _activeHoverTarget = target;
                if (target.Kind == FileKind.Folder && _folderWindow != null)
                {
                    _previewWindow?.HidePreview(releaseFileNow: false);
                    _folderWindow.ShowPreview(target);
                }
                else
                {
                    _folderWindow?.HidePreview();
                    _previewWindow?.ShowPreview(target);
                }
            }
            else if (isRecheck)
            {
                HideHoverPreview(releaseFileNow: false);
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("Hover query failed: " + ex.Message);
        }
        finally
        {
            if (seq == _hoverQuerySeq)
                _isCheckingHover = false;
        }
    }

    private void HideHoverPreview(bool releaseFileNow = false)
    {
        _hoverQuerySeq++; // لغو هر کوئری در حال اجرا تا پنجره بسته شده دوباره باز نشود
        _isCheckingHover = false;
        if (_activeHoverTarget != null)
            _lastPreviewClosedAt = DateTime.Now;
        _activeHoverTarget = null;
        _previewWindow?.HidePreview(releaseFileNow);
        _folderWindow?.HidePreview();
    }

    private static double Distance(System.Windows.Point a, System.Windows.Point b) =>
        Math.Abs(a.X - b.X) + Math.Abs(a.Y - b.Y);

    // ------------------------------------------------------------------ shutdown

    private void Application_Exit(object sender, ExitEventArgs e)
    {
        try
        {
            _pollTimer?.Stop();
            _updateTimer?.Stop();
            _autoOrganizer.Dispose();
            _workflowWatcher.Dispose();
            _hotkeyService.Dispose();
            _hoverWorker.Dispose();

            if (_trayIcon != null)
            {
                _trayIcon.Visible = false;
                _trayIcon.Dispose();
            }
            if (_trayIconHandle != IntPtr.Zero) NativeMethods.DestroyIcon(_trayIconHandle);

            _idleInstallTimer?.Stop();
            ShutdownFeatures();
            _previewWindow?.Close();
            _folderWindow?.Close();
            _showEvent?.Dispose();
            if (_singleInstanceMutex != null)
            {
                try { _singleInstanceMutex.ReleaseMutex(); } catch { }
                _singleInstanceMutex.Dispose();
            }
            AppLog.Info("Shamsa exited");
        }
        catch { }
    }
}
