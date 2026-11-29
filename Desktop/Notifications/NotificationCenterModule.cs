using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Shamsa.Desktop.Smart.Modes;
using Shamsa.Desktop.Widgets;
using Shamsa.Services;

namespace Shamsa.Desktop.Notifications;

/// <summary>
/// Background part of the notification center: fires the user's reminders, the azan reminder (a few minutes before
/// and at the azan, for the prayer city synced from the widgets / IP) and the day-before occasion notice.
/// All notices go through <see cref="SmartToast"/>, so they also land in <see cref="NotificationLog"/>.
/// </summary>
public sealed class NotificationCenterModule : IDesktopModule
{
    private DispatcherTimer? _timer;
    private DesktopSettings _s = new();
    private MediaPlayer? _player;

    public string Id => "notifications";
    public string DisplayName => "مرکز اعلان‌ها";
    public bool IsRunning => _timer != null;

    public void Apply(DesktopSettings settings)
    {
        _s = settings;
        bool needed = settings.Enabled && (settings.Notifications.Reminders.Count > 0 || settings.Prayer.AdhanReminder || settings.Notifications.OccasionNotice);
        if (!needed) { Stop(); return; }
        if (_timer != null) return;
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(15) };
        _timer.Tick += (_, _) => Tick();
        _timer.Start();
        Application.Current?.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(Tick));
    }

    public void Stop()
    {
        _timer?.Stop();
        _timer = null;
        _player?.Close(); _player = null;
    }

    public Window? CreatePreviewWindow(DesktopSettings settings) => null;

    private void Tick()
    {
        try { TickReminders(); } catch (Exception ex) { AppLog.Warn("Reminders: " + ex.Message); }
        try { TickAdhan(); } catch (Exception ex) { AppLog.Warn("Azan reminder: " + ex.Message); }
        try { TickOccasions(); } catch (Exception ex) { AppLog.Warn("Occasion notice: " + ex.Message); }
    }

    private static void TickReminders()
    {
        var now = DateTime.Now;
        var current = DesktopSettingsStore.Current;
        var due = current.Notifications.Reminders.Where(r => NotificationLogic.IsDue(r, now)).ToList();
        if (due.Count == 0) return;
        var s = current.Clone();
        foreach (var r in due)
        {
            // Long missed one-off reminders (PC was off) are still shown once, marked as late.
            bool late = now - r.At > TimeSpan.FromMinutes(10);
            SmartToast.Show("یادآور", r.Text + (late ? DesktopTheme.Digits($"\n(برای {r.At:HH:mm} بود)", true) : ""), "", seconds: 20);
            var copy = s.Notifications.Reminders.FirstOrDefault(x => x.Id == r.Id);
            if (copy != null) NotificationLogic.AfterFire(copy, now);
        }
        DesktopSettingsStore.Save(s);
    }

    private void TickAdhan()
    {
        var p = _s.Prayer;
        if (!p.AdhanReminder) return;
        var w = _s.Widgets;
        var next = PrayerClock.Next(w);
        var prev = PrayerClock.Previous(w);
        var due = NotificationLogic.AdhanDue(next == null ? null : (next.Name, next.AtCity, next.Remaining), prev, p.LeadMinutes, p.AtAdhan);
        if (due is not { } d || !NotificationLog.TryMarkAdhan(d.Key)) return;
        string city = WidgetCityData.ShortName(CityClock.Resolve(w).City);
        if (d.Kind == "now")
        {
            SmartToast.Show($"وقت اذان {PrayerBar.Short(d.Name)}", $"اذان {PrayerBar.Short(d.Name)} {city} — ساعت {PrayerClock.Clock(d.At)} به وقت {PrayerClock.ZoneName(w)}", "", seconds: 25);
            PlaySound(p.SoundPath);
        }
        else
        {
            var left = next?.Remaining ?? TimeSpan.Zero;
            SmartToast.Show($"{PrayerClock.Duration(left)} تا اذان {PrayerBar.Short(d.Name)}", $"اذان {PrayerBar.Short(d.Name)} {city} ساعت {PrayerClock.Clock(d.At)} به وقت {PrayerClock.ZoneName(w)}", "", seconds: 12);
        }
    }

    private void PlaySound(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path) || ShellInteropSafeFullscreen()) return;
        try
        {
            _player ??= new MediaPlayer();
            _player.Open(new Uri(path));
            _player.Volume = 0.8;
            _player.Play();
        }
        catch (Exception ex) { AppLog.Warn("Azan sound: " + ex.Message); }
    }

    private bool ShellInteropSafeFullscreen()
    {
        try { return GameMode.GameModeModule.Active; } catch { return false; }
    }

    private void TickOccasions()
    {
        if (!_s.Notifications.OccasionNotice || DateTime.Now.Hour < 9 || NotificationLog.LastOccasionNotice.Date == DateTime.Today) return;
        NotificationLog.LastOccasionNotice = DateTime.Today;
        var tomorrow = PersianHolidays.For(DateTime.Today.AddDays(1));
        if (tomorrow.Count == 0) return;
        bool holiday = tomorrow.Any(o => o.IsHoliday);
        SmartToast.Show(holiday ? "فردا تعطیل است" : "مناسبت فردا", string.Join("، ", tomorrow.Select(o => o.Title)) +
            (tomorrow.Any(o => o.IsLunar) ? "\n" + PersianHolidays.LunarNote : ""), "", seconds: 14);
    }
}
