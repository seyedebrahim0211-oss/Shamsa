using Shamsa.Desktop;
using Shamsa.FolderStudio;
using Shamsa.Recording;
using Shamsa.Services;

namespace Shamsa;

/// <summary>Glue between the app shell and the recorder, folder studio and desktop-environment modules.</summary>
public partial class App
{
    private void InitializeFeatures()
    {
        // Order matters for shortcut conflicts: the donut (ApplySettings) and recorder report first,
        // then desktop modules register and are refused if they would collide.
        try { RecorderFeature.Initialize(); }
        catch (Exception ex) { AppLog.Error("Recorder initialisation failed", ex); }
        try { DesktopFeature.Initialize(); }
        catch (Exception ex) { AppLog.Error("Desktop environment initialisation failed", ex); }
        WireVoiceCommands();
    }

    /// <summary>Persian voice commands → window manager, saved layouts and the recorder.</summary>
    private void WireVoiceCommands()
    {
        Desktop.Voice.VoiceCommands.LayoutCommand += layout => Dispatcher.BeginInvoke(() =>
        {
            if (!Desktop.WindowManager.WindowManagerModule.RequestLayout(layout))
                Notifier.Show("مدیر پنجره‌ها روشن نیست؛ از استودیو دسکتاپ فعالش کن.");
        });
        Desktop.Voice.VoiceCommands.LayoutProfileCommand += name => Dispatcher.BeginInvoke(async () =>
        {
            var layouts = DesktopSettingsStore.Current.Layouts;
            LayoutProfile? profile = name.StartsWith('#') && int.TryParse(name[1..], out int n) && n >= 1 && n <= layouts.Count
                ? layouts[n - 1]
                : layouts.FirstOrDefault(l => string.Equals(l.Name, name, StringComparison.OrdinalIgnoreCase))
                  ?? layouts.FirstOrDefault(l => l.Name.Contains(name, StringComparison.OrdinalIgnoreCase));
            if (profile == null) { Notifier.Show($"حالت کاری «{name}» پیدا نشد."); return; }
            try { await Desktop.Rules.LayoutProfiles.RestoreAsync(profile); }
            catch (Exception ex) { AppLog.Error("Voice layout restore failed", ex); }
        });
        Desktop.Voice.VoiceCommands.AppCommand += cmd => Dispatcher.BeginInvoke(() =>
        {
            if (cmd == "screenshot") RecorderFeature.TakeScreenshot();
            else if (cmd == "record") RecorderFeature.ToggleRecording();
            else if (cmd == "pause") RecorderFeature.PauseResume();
        });
    }

    private void ShutdownFeatures()
    {
        try { DesktopFeature.Shutdown(); }
        catch (Exception ex) { AppLog.Warn("Desktop shutdown: " + ex.Message); }
        try { RecorderFeature.Shutdown(); }
        catch (Exception ex) { AppLog.Warn("Recorder shutdown: " + ex.Message); }
        try { HotkeyRegistry.Dispose(); } catch { }
    }

    private static bool FeatureBusy() => RecorderFeature.IsBusy;

    /// <summary>Handles feature command lines (Explorer verbs, shortcuts). Returns true when consumed.</summary>
    private bool HandleFeatureArgs(string[] args)
    {
        if (args.Length == 0) return false;
        try
        {
            if (TryHandleFolderArgs(args)) return true;
            bool Has(string a) => args.Any(x => x.Equals(a, StringComparison.OrdinalIgnoreCase));
            // --action <action> "file"…: Explorer's Negarkhaneh menu (one process per selected file → batched into one job)
            int actionAt = Array.FindIndex(args, a => a.Equals("--action", StringComparison.OrdinalIgnoreCase));
            if (actionAt >= 0 && actionAt + 1 < args.Length)
            {
                string action = args[actionAt + 1];
                var files = args.Skip(actionAt + 2).Select(a => a.Trim('"')).Where(p => File.Exists(p) || Directory.Exists(p)).ToList();
                if (Views.MediaActions.IsKnownAction(action) && files.Count > 0) QueueExplorerAction(action, files);
                return true;
            }
            if (Has("--queue")) { Views.JobQueueWindow.ShowQueue(); return true; }
            if (Has("--media-settings")) { Views.MediaToolsSettingsWindow.ShowSettings(); return true; }
            // --trim "file": open the video/audio trim window (shortcuts, Explorer verbs, scripts)
            int trimAt = Array.FindIndex(args, a => a.Equals("--trim", StringComparison.OrdinalIgnoreCase));
            if (trimAt >= 0 && trimAt + 1 < args.Length && File.Exists(args[trimAt + 1]))
            {
                if (Views.FfmpegSetupWindow.EnsureAvailable("برای برش ویدیو و صدا موتور FFmpeg لازم است."))
                    Views.MediaTrimWindow.Open(args[trimAt + 1]);
                return true;
            }
            if (Has("--recorder")) { OpenHub("capture.recorder"); return true; }
            if (Has("--screenshot")) { RecorderFeature.TakeScreenshot(); return true; }
            if (Has("--folder-studio-window")) { OpenHub("folders.studio"); return true; }
            if (Has("--desktop-studio")) { OpenHub("desktop.home"); return true; }
            string? hubPage = args.FirstOrDefault(a => a.StartsWith("--page=", StringComparison.OrdinalIgnoreCase));
            if (hubPage != null) { OpenHub(hubPage["--page=".Length..]); return true; }
            if (Has("--launcher")) { DesktopFeature.ShowLauncher(); return true; }
            if (Has("--restore-desktop")) { DesktopFeature.RestoreWindowsDesktop(); Notifier.Show("دسکتاپ پیش‌فرض ویندوز بازگردانده شد."); return true; }
            string? studioPage = args.FirstOrDefault(a => a.StartsWith("--desktop-studio=", StringComparison.OrdinalIgnoreCase));
            if (studioPage != null) { DesktopFeature.ShowStudio(studioPage["--desktop-studio=".Length..]); return true; }
            // Self-test / studio: a module's safe standalone preview window (no AppBar, hooks or hotkeys).
            string? preview = args.FirstOrDefault(a => a.StartsWith("--desktop-preview=", StringComparison.OrdinalIgnoreCase));
            if (preview != null)
            {
                var module = DesktopFeature.Find(preview["--desktop-preview=".Length..]);
                var w = module?.CreatePreviewWindow(DesktopSettingsStore.Current.Clone());
                if (w != null) { w.Show(); return true; }
            }
        }
        catch (Exception ex) { AppLog.Error("Handling feature arguments failed", ex); }
        return false;
    }

    private readonly Dictionary<string, List<string>> _pendingExplorerActions = new(StringComparer.OrdinalIgnoreCase);
    private System.Windows.Threading.DispatcherTimer? _explorerActionTimer;

    /// <summary>
    /// Explorer starts one process per selected file; collect them for a moment so ten selected photos
    /// become a single job (one notification, one progress) instead of ten.
    /// </summary>
    private void QueueExplorerAction(string action, List<string> files)
    {
        if (!_pendingExplorerActions.TryGetValue(action, out var list))
            _pendingExplorerActions[action] = list = new List<string>();
        foreach (var f in files)
            if (!list.Contains(f, StringComparer.OrdinalIgnoreCase)) list.Add(f);
        _explorerActionTimer ??= new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
        _explorerActionTimer.Stop();
        _explorerActionTimer.Tick -= FlushExplorerActions;
        _explorerActionTimer.Tick += FlushExplorerActions;
        _explorerActionTimer.Start();
    }

    private void FlushExplorerActions(object? sender, EventArgs e)
    {
        _explorerActionTimer?.Stop();
        var batch = _pendingExplorerActions.ToList();
        _pendingExplorerActions.Clear();
        foreach (var (action, files) in batch)
        {
            try
            {
                int ahead = JobQueue.PendingCount;
                var job = Views.MediaActions.Start(action, files);
                if (job != null)
                    Notifier.Show(ahead > 0
                        ? $"«{job.Label}» برای {files.Count} فایل به صف اضافه شد ({ahead} کار جلوتر)."
                        : $"«{job.Label}» برای {files.Count} فایل شروع شد.");
            }
            catch (Exception ex) { AppLog.Error("Explorer action failed", ex); }
        }
    }

    /// <summary>
    /// Explorer verbs for the folder studio (--folder-studio "dir", --folder-lock "dir", --unlock "file.shamsalock")
    /// open the studio page inside the hub instead of a separate window.
    /// </summary>
    private bool TryHandleFolderArgs(string[] args)
    {
        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            string? value = i + 1 < args.Length ? args[i + 1].Trim('"') : null;
            if (a.Equals("--folder-studio", StringComparison.OrdinalIgnoreCase))
            {
                var w = OpenHub("folders.studio").OpenFolderStudio(0);
                if (value != null && Directory.Exists(value)) w.AddFolders(new[] { value });
                return true;
            }
            if (a.Equals("--folder-lock", StringComparison.OrdinalIgnoreCase))
            {
                var w = OpenHub("folders.studio").OpenFolderStudio(1);
                if (value != null && Directory.Exists(value)) w.SetLockFolder(value);
                return true;
            }
            if (a.Equals("--unlock", StringComparison.OrdinalIgnoreCase))
            {
                var w = OpenHub("folders.studio").OpenFolderStudio(1);
                if (value != null && File.Exists(value)) w.SetVault(value);
                return true;
            }
        }
        return false;
    }

    private void WireFeatureEvents(Views.ToolsDashboardWindow dashboard)
    {
        dashboard.OpenRecorderRequested += () => OpenHub("capture.recorder");
        dashboard.OpenFolderStudioRequested += () => OpenHub("folders.studio");
    }

    private void AddFeatureTrayItems(System.Windows.Forms.ContextMenuStrip menu)
    {
        menu.Items.Add("🎥 ضبط صفحه (Ctrl+Alt+R)", null, (_, _) => OpenHub("capture.recorder"));
        menu.Items.Add("📸 اسکرین‌شات (Ctrl+Alt+S)", null, (_, _) => RecorderFeature.TakeScreenshot());
        menu.Items.Add("🎨 استودیو پوشه: آیکون و قفل", null, (_, _) => OpenHub("folders.studio"));
        menu.Items.Add("📋 صف کارهای رسانه", null, (_, _) => Views.JobQueueWindow.ShowQueue());
        menu.Items.Add("⚙ ابزارهای رسانه: پریست‌ها، واترمارک، زیرنویس", null, (_, _) => Views.MediaToolsSettingsWindow.ShowSettings());
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add("🖥 استودیو دسکتاپ (نوار بالا، داک، پنجره‌ها)", null, (_, _) => OpenHub("desktop.home"));
        menu.Items.Add("🧩 ویجت‌ها و اوقات شرعی", null, (_, _) => OpenHub("desktop.widgets"));
        var layouts = new System.Windows.Forms.ToolStripMenuItem("چیدمان‌های شخصی");
        layouts.DropDownItems.Add("مدیریت چیدمان‌ها");
        layouts.DropDownOpening += (_, _) =>
        {
            while (layouts.DropDownItems.Count > 0) layouts.DropDownItems[0].Dispose();
            var catalog = DesktopSettingsStore.Current.PersonalLayouts;
            foreach (var p in catalog.Saved)
                layouts.DropDownItems.Add(p.Name.Replace("&", "&&"), null, (_, _) => ShowNotification(PersonalLayoutCommands.Apply(p.Id)));
            if (catalog.BeforeSwitch != null)
                layouts.DropDownItems.Add("برگرداندن آخرین جابه‌جایی", null, (_, _) => ShowNotification(PersonalLayoutCommands.Undo()));
            if (layouts.DropDownItems.Count > 0) layouts.DropDownItems.Add(new System.Windows.Forms.ToolStripSeparator());
            layouts.DropDownItems.Add("مدیریت چیدمان‌ها…", null, (_, _) => OpenHub("desktop.layouts"));
        };
        menu.Items.Add(layouts);
        menu.Items.Add("🖌 شخصی‌سازی ویندوز", null, (_, _) => OpenHub("personalize"));
        var l = DesktopSettingsStore.Current.Launcher;
        menu.Items.Add($"🔍 جستجوی سریع ({GlobalHotkeyService.FormatShortcut(l.HotkeyModifiers, l.HotkeyKey)})", null, (_, _) => DesktopFeature.ShowLauncher());
        menu.Items.Add("🎛 مرکز کنترل", null, (_, _) => DesktopEvents.RequestControlCenter());
        menu.Items.Add("↺ بازگردانی دسکتاپ ویندوز", null, (_, _) => DesktopFeature.RestoreWindowsDesktop());
    }
}
