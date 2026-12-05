using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Threading;
using NAudio.CoreAudioApi;
using Shamsa.Desktop.Launcher;
using Shamsa.Services;

namespace Shamsa.Desktop.Voice;

/// <summary>Runs a <see cref="VoiceMatch"/> and returns the line shown in the voice toast.</summary>
internal static class VoiceActions
{
    private static VoiceMatch? _last;
    private static readonly List<DispatcherTimer> Timers = new();

    public static string Execute(VoiceMatch match)
    {
        if (match.Kind == VoiceIntentKind.Repeat)
        {
            if (_last == null) return "فرمان قبلی‌ای نیست.";
            match = _last;
        }
        else _last = match;

        try
        {
            switch (match.Kind)
            {
                case VoiceIntentKind.Command:
                    match.Command!.Run();
                    return match.Description;
                case VoiceIntentKind.OpenApp:
                    VoiceCommands.RunApp(match.App!);
                    return match.Description;
                case VoiceIntentKind.Search:
                    if (!LauncherModule.OpenWithQuery(match.Text ?? "")) DesktopEvents.RequestLauncher();
                    return match.Description;
                case VoiceIntentKind.VolumeSet:
                    return SetVolume(match.Number / 100f, relative: false);
                case VoiceIntentKind.VolumeStep:
                    return SetVolume(match.Number / 100f, relative: true);
                case VoiceIntentKind.Time:
                    return VoiceIntents.PersianTime(DateTime.Now);
                case VoiceIntentKind.Date:
                    return "امروز " + VoiceIntents.PersianDate(DateTime.Now);
                case VoiceIntentKind.Timer:
                    StartTimer(match.Number);
                    return match.Description + " شروع شد";
                case VoiceIntentKind.CloseWindow:
                    return ForegroundWindow(close: true);
                case VoiceIntentKind.MinimizeWindow:
                    return ForegroundWindow(close: false);
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("Voice action failed: " + ex.Message);
            return "اجرا نشد: " + ex.Message;
        }
        return match.Description;
    }

    // ------------------------------------------------------------------ volume (Core Audio, exact level)

    private static string SetVolume(float value, bool relative)
    {
        using var enumerator = new MMDeviceEnumerator();
        using var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        var volume = device.AudioEndpointVolume;
        float level = Math.Clamp(relative ? volume.MasterVolumeLevelScalar + value : value, 0f, 1f);
        volume.MasterVolumeLevelScalar = level;
        if (level > 0 && volume.Mute) volume.Mute = false;
        return $"صدا: {VoiceIntents.Fa((int)Math.Round(level * 100))}٪";
    }

    // ------------------------------------------------------------------ timer

    private static void StartTimer(int seconds)
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(seconds) };
        string label = VoiceIntents.Duration(seconds);
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            Timers.Remove(timer);
            System.Media.SystemSounds.Exclamation.Play();
            VoiceToast.Show($"⏰ تایمر {label} تمام شد", true);
            Notifier.Show($"⏰ تایمر {label} تمام شد");
        };
        Timers.Add(timer);
        timer.Start();
    }

    // ------------------------------------------------------------------ foreground window

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hWnd, StringBuilder name, int max);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(IntPtr hWnd, int cmd);

    private static string ForegroundWindow(bool close)
    {
        IntPtr hwnd = GetForegroundWindow();
        var cls = new StringBuilder(64);
        GetClassName(hwnd, cls, cls.Capacity);
        // never close the desktop or the taskbar
        if (hwnd == IntPtr.Zero || cls.ToString() is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd")
            return "پنجره‌ای باز نیست.";
        if (close) PostMessage(hwnd, 0x0010 /* WM_CLOSE */, IntPtr.Zero, IntPtr.Zero);
        else ShowWindowAsync(hwnd, 6 /* SW_MINIMIZE */);
        return close ? "پنجره بسته شد" : "پنجره کوچک شد";
    }
}
