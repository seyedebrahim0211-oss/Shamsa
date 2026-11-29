using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Microsoft.Win32;
using StudioUi = Shamsa.Desktop.ControlCenter.StudioUi;
using Shamsa.Desktop.Smart.Modes;
using Shamsa.Desktop.Widgets;

namespace Shamsa.Desktop.Notifications;

/// <summary>Prayer times for the top bar (next azan chip + today's times) and the notification center's studio page.</summary>
public static class PrayerBar
{
    private static readonly HashSet<string> Hidden = new() { "نیمه‌شب شرعی" };

    /// <summary>«اذان مغرب» → «مغرب».</summary>
    public static string Short(string name) => name.StartsWith("اذان ") ? name[5..] : name;

    /// <summary>Chip text: «مغرب ۱۷:۰۲» or «مغرب ۱۷:۰۲ · ۲۵ دقیقه».</summary>
    public static string ChipText(string name, DateTime at, TimeSpan remaining, bool countdown)
    {
        string t = $"{Short(name)} {PrayerClock.Clock(at)}";
        if (countdown && remaining > TimeSpan.Zero && remaining < TimeSpan.FromHours(6)) t += " · " + PrayerClock.Duration(remaining);
        return t;
    }

    /// <summary>Today's times in the prayer city's clock (null when they cannot be computed).</summary>
    public static List<(string Name, DateTime At)>? Today(WidgetsSettings w)
    {
        try
        {
            var loc = CityClock.Resolve(w);
            var zone = CityClock.PrayerZone(w);
            var now = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, zone);
            var t = PrayerTimes.Compute(now.Date, loc.Latitude, loc.Longitude, w.PrayerMethod, zone.GetUtcOffset(now).TotalHours);
            return t.All.Where(x => !Hidden.Contains(x.Name)).ToList();
        }
        catch { return null; }
    }

    /// <summary>A compact two-column grid of today's times, the next one highlighted.</summary>
    internal static FrameworkElement TodayGrid(DesktopSettings s, bool compact)
    {
        var times = Today(s.Widgets);
        if (times == null) return new TextBlock { Text = "محاسبهٔ اوقات شرعی ممکن نشد.", Foreground = DesktopTheme.MutedBrush };
        string? next = PrayerClock.Next(s.Widgets)?.Name;
        var grid = new UniformGrid { Columns = compact ? 3 : 2 };
        foreach (var (name, at) in times)
        {
            bool hot = name == next;
            var cell = new Border
            {
                CornerRadius = new CornerRadius(8), Padding = new Thickness(6, 3, 6, 3), Margin = new Thickness(2),
                Background = hot ? DesktopTheme.AccentBrush(s) : DesktopTheme.HoverBrush
            };
            var col = new StackPanel();
            col.Children.Add(new TextBlock { Text = name, FontSize = 11.5, Foreground = hot ? Brushes.White : DesktopTheme.MutedBrush, TextAlignment = TextAlignment.Center });
            col.Children.Add(new TextBlock { Text = at == DateTime.MinValue ? "—" : PrayerClock.Clock(at), FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = hot ? Brushes.White : DesktopTheme.TextBrush, TextAlignment = TextAlignment.Center });
            cell.Child = col;
            grid.Children.Add(cell);
        }
        return grid;
    }

    // ------------------------------------------------------------------ studio page «مرکز اعلان‌ها و اذان»

    public static UIElement BuildStudioPage(DesktopSettings s, Action changed, Action rebuild)
    {
        var page = new StackPanel();
        var n = s.Notifications;
        var p = s.Prayer;

        var center = StudioUi.Card(page, "مرکز اعلان‌ها", "زنگولهٔ نوار بالا: اعلان‌های نگارخانه (با تاریخچهٔ ماندگار)، مناسبت‌ها و تعطیلات، اوقات شرعی و یادآورهای شما در یک پنل.");
        var cb = StudioUi.Body(center);
        cb.Children.Add(StudioUi.Toggle("زنگوله در نوار بالا", null, s.TopBar.ShowNotifications, v => s.TopBar.ShowNotifications = v, changed));
        cb.Children.Add(StudioUi.Toggle("مناسبت‌های پیش رو در پنل", null, n.ShowOccasions, v => n.ShowOccasions = v, changed));
        cb.Children.Add(StudioUi.Labeled("بازهٔ مناسبت‌ها", StudioUi.Combo(new[] { ("7", "یک هفته"), ("10", "۱۰ روز"), ("14", "دو هفته"), ("30", "یک ماه") },
            n.OccasionDays.ToString(), v => n.OccasionDays = int.Parse(v), changed)));
        cb.Children.Add(StudioUi.Toggle("اعلان روز قبل از تعطیلی یا مناسبت", "هر روز یک بار، بعد از ساعت ۹ صبح", n.OccasionNotice, v => n.OccasionNotice = v, changed));
        cb.Children.Add(StudioUi.Button("نمایش یک اعلان آزمایشی", () => SmartToast.Show("اعلان آزمایشی", "این اعلان در مرکز اعلان‌های نوار بالا هم ثبت می‌شود.", "", seconds: 6)));

        var prayer = StudioUi.Card(page, "اوقات شرعی و یادآور اذان", "شهر و روش محاسبه همان تنظیمات ویجت‌هاست (و اگر همگام‌سازی با IP روشن باشد، شهر خودکار به‌روز می‌شود). ساعت‌ها به وقت " + PrayerClock.ZoneName(s.Widgets) + " نمایش داده می‌شوند.");
        var pb = StudioUi.Body(prayer);
        pb.Children.Add(StudioUi.Muted("شهر فعلی: " + WidgetCityData.ShortName(CityClock.Resolve(s.Widgets).City)));
        pb.Children.Add(StudioUi.Toggle("اذان بعدی در نوار بالا", "کلیک روی آن، اوقات کامل امروز را نشان می‌دهد", p.ShowInTopBar, v => p.ShowInTopBar = v, changed));
        pb.Children.Add(StudioUi.Toggle("شمارش معکوس کنار نام اذان", null, p.ShowCountdown, v => p.ShowCountdown = v, changed));
        pb.Children.Add(StudioUi.Toggle("یادآور اذان", null, p.AdhanReminder, v => p.AdhanReminder = v, changed));
        pb.Children.Add(StudioUi.Labeled("یادآوری پیش از اذان", StudioUi.Combo(new[] { ("0", "فقط سر وقت"), ("5", "۵ دقیقه قبل"), ("10", "۱۰ دقیقه قبل"), ("15", "۱۵ دقیقه قبل"), ("30", "نیم ساعت قبل") },
            p.LeadMinutes.ToString(), v => p.LeadMinutes = int.Parse(v), changed)));
        pb.Children.Add(StudioUi.Toggle("اعلان سر وقت اذان", null, p.AtAdhan, v => p.AtAdhan = v, changed));
        var sound = StudioUi.Muted(string.IsNullOrWhiteSpace(p.SoundPath) ? "صدای اذان: بی‌صدا" : "صدای اذان: " + Path.GetFileName(p.SoundPath));
        pb.Children.Add(sound);
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(StudioUi.Button("انتخاب فایل صدای اذان…", () =>
        {
            var dlg = new OpenFileDialog { Filter = "صدا|*.mp3;*.wav;*.wma;*.m4a" };
            if (dlg.ShowDialog() == true) { p.SoundPath = dlg.FileName; sound.Text = "صدای اذان: " + Path.GetFileName(dlg.FileName); changed(); }
        }));
        row.Children.Add(StudioUi.Button("بی‌صدا", () => { p.SoundPath = ""; sound.Text = "صدای اذان: بی‌صدا"; changed(); }));
        pb.Children.Add(row);
        pb.Children.Add(StudioUi.Muted("صدا هنگام بازی یا ویدیوی تمام‌صفحه پخش نمی‌شود."));
        var times = StudioUi.Card(page, "اوقات امروز");
        StudioUi.Body(times).Children.Add(TodayGrid(s, compact: true));

        var rem = StudioUi.Card(page, "یادآورها", "یادآورها سر وقت به‌صورت اعلان نمایش داده می‌شوند و در پنل زنگوله هم دیده می‌شوند.");
        var rb = StudioUi.Body(rem);
        var now = DateTime.Now;
        var list = NotificationLogic.Upcoming(n.Reminders, now);
        if (list.Count == 0) rb.Children.Add(StudioUi.Muted("یادآوری ثبت نشده است."));
        foreach (var r in list)
        {
            var dp = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
            string id = r.Id;
            var del = StudioUi.Button("حذف", () => { n.Reminders.RemoveAll(x => x.Id == id); changed(); rebuild(); });
            del.Margin = new Thickness(8, 0, 0, 0);
            DockPanel.SetDock(del, System.Windows.Controls.Dock.Left);
            dp.Children.Add(del);
            dp.Children.Add(new TextBlock { Text = r.Text + "  —  " + NotificationLogic.When(r, now), Foreground = DesktopTheme.TextBrush, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap });
            rb.Children.Add(dp);
        }
        int done = n.Reminders.Count(r => r.Fired);
        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        actions.Children.Add(StudioUi.Button("+ یادآور تازه", () => ReminderDialog.Show(Application.Current?.MainWindow, r => { n.Reminders.Add(r); rebuild(); }), "AccentButton"));
        if (done > 0) actions.Children.Add(StudioUi.Button(DesktopTheme.Digits($"پاک کردن {done} یادآور انجام‌شده", true), () => { n.Reminders.RemoveAll(r => r.Fired); changed(); rebuild(); }));
        rb.Children.Add(actions);
        return page;
    }
}
