using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using Microsoft.Win32;
using StudioUi = Shamsa.Desktop.ControlCenter.StudioUi;
using Shamsa.Desktop.Smart.Modes;
using Shamsa.Desktop.TopBar;
using Shamsa.Desktop.Widgets;
using Shamsa.Services;

namespace Shamsa.Desktop.Notifications;

/// <summary>The panel under the top bar's bell: today, prayer times, reminders, coming occasions and recent notices.</summary>
internal sealed class NotificationCenterPanel : Border
{
    private static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    private readonly DesktopSettings _s;
    private readonly Action _close;

    public NotificationCenterPanel(DesktopSettings s, Action close)
    {
        _s = s; _close = close;
        Width = 390;
        MaxHeight = Math.Max(360, SystemParameters.WorkArea.Height - 80);
        Margin = new Thickness(12);
        Padding = new Thickness(14, 12, 14, 12);
        CornerRadius = new CornerRadius(Math.Max(12, s.Theme.CornerRadius));
        Background = DesktopTheme.GlassBrush(s, 1.45);
        BorderBrush = DesktopTheme.BorderBrush(s);
        BorderThickness = new Thickness(1);
        Effect = new DropShadowEffect { BlurRadius = 24, ShadowDepth = 4, Opacity = 0.45 };
        FlowDirection = FlowDirection.RightToLeft;
        System.Windows.Documents.TextElement.SetFontFamily(this, DesktopTheme.Font);
        Build();
    }

    private static TextBlock T(string text, double size = 13, bool muted = false, FontWeight? weight = null) => new()
    {
        Text = text, FontSize = size, Foreground = muted ? DesktopTheme.MutedBrush : DesktopTheme.TextBrush,
        FontWeight = weight ?? FontWeights.Normal, TextWrapping = TextWrapping.Wrap
    };

    private static TextBlock G(string glyph, double size, Brush brush) => new()
    {
        Text = glyph, FontFamily = IconFont, FontSize = size, Foreground = brush, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 0)
    };

    private StackPanel Section(StackPanel root, string glyph, string title, string? actionText = null, Action? action = null)
    {
        var head = new DockPanel { Margin = new Thickness(0, 12, 0, 4) };
        if (actionText != null && action != null)
        {
            var a = T(actionText, 12); a.Foreground = DesktopTheme.AccentBrush(_s); a.Cursor = Cursors.Hand;
            a.MouseLeftButtonUp += (_, e) => { e.Handled = true; try { action(); } catch (Exception ex) { AppLog.Warn("Notice panel: " + ex.Message); } };
            DockPanel.SetDock(a, System.Windows.Controls.Dock.Left);
            head.Children.Add(a);
        }
        var title1 = new StackPanel { Orientation = Orientation.Horizontal };
        title1.Children.Add(G(glyph, 13, DesktopTheme.AccentBrush(_s)));
        var tt = T("  " + title, 13, weight: FontWeights.SemiBold); title1.Children.Add(tt);
        head.Children.Add(title1);
        root.Children.Add(head);
        var body = new StackPanel();
        root.Children.Add(body);
        return body;
    }

    private Border Row(UIElement content)
    {
        var b = new Border { Child = content, Padding = new Thickness(8, 5, 8, 5), Margin = new Thickness(0, 1, 0, 1), CornerRadius = new CornerRadius(8), Background = DesktopTheme.HoverBrush };
        return b;
    }

    private void Build()
    {
        var root = new StackPanel();
        var now = DateTime.Now;

        // ---- today
        var cityNow = CityClock.Now(_s.Widgets);
        root.Children.Add(T(PersianDate.Days[(int)cityNow.DayOfWeek] + " " + PersianDate.Long(cityNow, true), 16, weight: FontWeights.Bold));
        root.Children.Add(T(HijriLong(cityNow) + "  ·  ‪" + cityNow.ToString("d MMMM yyyy", System.Globalization.CultureInfo.InvariantCulture) + "‬", 12, true));
        foreach (var o in PersianHolidays.For(cityNow.Date))
        {
            var t = T("● " + o.Title, 12.5); if (o.IsHoliday) t.Foreground = new SolidColorBrush(Color.FromRgb(0xFB, 0x71, 0x85));
            root.Children.Add(t);
        }

        // ---- prayer
        if (_s.Prayer.ShowInTopBar || _s.Prayer.AdhanReminder)
        {
            var body = Section(root, "", "اوقات شرعی " + WidgetCityData.ShortName(CityClock.Resolve(_s.Widgets).City), "تنظیمات", () => Studio("notifcenter"));
            body.Children.Add(PrayerBar.TodayGrid(_s, compact: true));
            if (PrayerClock.Next(_s.Widgets) is { } n)
            {
                var nx = T($"{PrayerClock.Duration(n.Remaining)} تا اذان {PrayerBar.Short(n.Name)} (ساعت {PrayerClock.Clock(n.AtCity)})", 12.5);
                nx.Foreground = DesktopTheme.AccentBrush(_s); nx.Margin = new Thickness(0, 4, 0, 0);
                body.Children.Add(nx);
            }
        }

        // ---- reminders
        var rem = Section(root, "", "یادآورها", "+ یادآور تازه", () => { _close(); ReminderDialog.Show(); });
        var upcoming = NotificationLogic.Upcoming(_s.Notifications.Reminders, now).Take(6).ToList();
        if (upcoming.Count == 0) rem.Children.Add(T("یادآوری نداری. با «+ یادآور تازه» یکی بساز.", 12, true));
        foreach (var r in upcoming)
        {
            var dp = new DockPanel();
            var del = G("", 11, DesktopTheme.MutedBrush); del.Cursor = Cursors.Hand; del.ToolTip = "حذف";
            string id = r.Id;
            del.MouseLeftButtonUp += (_, e) => { e.Handled = true; RemoveReminder(id); _close(); };
            DockPanel.SetDock(del, System.Windows.Controls.Dock.Left);
            dp.Children.Add(del);
            var col = new StackPanel();
            col.Children.Add(T(r.Text, 13));
            col.Children.Add(T(NotificationLogic.When(r, now), 11.5, true));
            dp.Children.Add(col);
            rem.Children.Add(Row(dp));
        }

        // ---- occasions
        if (_s.Notifications.ShowOccasions)
        {
            var occ = Section(root, "", "مناسبت‌های پیش رو");
            var list = NotificationLogic.UpcomingOccasions(now.Date.AddDays(1), _s.Notifications.OccasionDays);
            if (list.Count == 0) occ.Children.Add(T(DesktopTheme.Digits($"در {_s.Notifications.OccasionDays} روز آینده مناسبتی نیست.", true), 12, true));
            foreach (var (date, o) in list.Take(8))
            {
                var dp = new DockPanel();
                var d = T(PersianDate.Days[(int)date.DayOfWeek] + " " + PersianDate.Short(date, true), 11.5, true);
                DockPanel.SetDock(d, System.Windows.Controls.Dock.Left);
                dp.Children.Add(d);
                var t = T(o.Title, 12.5); if (o.IsHoliday) t.Foreground = new SolidColorBrush(Color.FromRgb(0xFB, 0x71, 0x85));
                dp.Children.Add(t);
                occ.Children.Add(Row(dp));
            }
            if (list.Any(x => x.Occasion.IsLunar)) occ.Children.Add(T(PersianHolidays.LunarNote, 10.5, true));
        }

        // ---- notices
        var items = NotificationLog.Items();
        var notes = Section(root, "", "اعلان‌های اخیر", items.Length > 0 ? "پاک کردن" : null, () => { NotificationLog.Clear(); _close(); });
        if (items.Length == 0) notes.Children.Add(T("اعلانی نیست.", 12, true));
        foreach (var n in items.Take(12))
        {
            var dp = new DockPanel();
            var when = T(n.Created.Date == now.Date ? DesktopTheme.Digits(n.Created.ToString("HH:mm"), true) : PersianDate.Short(n.Created, true), 11, true);
            DockPanel.SetDock(when, System.Windows.Controls.Dock.Left);
            dp.Children.Add(when);
            var col = new StackPanel();
            col.Children.Add(T(n.Title, 12.5, weight: FontWeights.SemiBold));
            if (!string.IsNullOrWhiteSpace(n.Body)) col.Children.Add(T(n.Body, 11.5, true));
            dp.Children.Add(col);
            notes.Children.Add(Row(dp));
        }

        // ---- footer
        var foot = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
        foot.Children.Add(Link("اعلان‌های ویندوز", () => Process.Start(new ProcessStartInfo("ms-actioncenter:") { UseShellExecute = true })));
        foot.Children.Add(Link("تقویم", () => Process.Start(new ProcessStartInfo("outlookcal:") { UseShellExecute = true })));
        foot.Children.Add(Link("تنظیمات مرکز اعلان‌ها", () => Studio("notifcenter")));
        root.Children.Add(foot);

        Child = new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        NotificationLog.MarkSeen();
    }

    private TextBlock Link(string text, Action a)
    {
        var t = T(text, 12); t.Foreground = DesktopTheme.AccentBrush(_s); t.Cursor = Cursors.Hand; t.Margin = new Thickness(0, 0, 14, 0);
        t.MouseLeftButtonUp += (_, e) => { e.Handled = true; _close(); try { a(); } catch (Exception ex) { AppLog.Warn("Notice panel link: " + ex.Message); } };
        return t;
    }

    private void Studio(string page) { _close(); DesktopEvents.RequestStudio(page); }

    private static void RemoveReminder(string id)
    {
        var s = DesktopSettingsStore.Current.Clone();
        if (s.Notifications.Reminders.RemoveAll(r => r.Id == id) > 0) DesktopSettingsStore.Save(s);
    }

    private static readonly string[] HijriMonths = { "محرم", "صفر", "ربیع‌الاول", "ربیع‌الثانی", "جمادی‌الاول", "جمادی‌الثانی", "رجب", "شعبان", "رمضان", "شوال", "ذی‌القعده", "ذی‌الحجه" };

    internal static string HijriLong(DateTime d)
    {
        try
        {
            var h = new System.Globalization.UmAlQuraCalendar();
            return DesktopTheme.Digits($"{h.GetDayOfMonth(d)} {HijriMonths[h.GetMonth(d) - 1]} {h.GetYear(d)}", true);
        }
        catch { return ""; }
    }
}

/// <summary>Small activatable window to add a reminder (the bar's popups never take keyboard focus).</summary>
internal static class ReminderDialog
{
    public static void Show(Window? owner = null, Action<UserReminder>? added = null)
    {
        var w = new Window
        {
            Title = "یادآور تازه — نگارخانه", Width = 400, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
            FlowDirection = FlowDirection.RightToLeft, FontFamily = DesktopTheme.Font, Topmost = owner == null, Owner = owner,
            Background = new SolidColorBrush(Color.FromRgb(0x14, 0x1C, 0x2E)), Foreground = DesktopTheme.TextBrush
        };
        var root = new StackPanel { Margin = new Thickness(18) };
        root.Children.Add(new TextBlock { Text = "چه چیزی را یادآوری کنم؟", Foreground = DesktopTheme.TextBrush, Margin = new Thickness(0, 0, 0, 4) });
        var text = new TextBox { Padding = new Thickness(6, 4, 6, 4), FontSize = 14 };
        root.Children.Add(text);
        root.Children.Add(new TextBlock { Text = "ساعت (مثلاً ۱۴:۳۰)", Foreground = DesktopTheme.TextBrush, Margin = new Thickness(0, 10, 0, 4) });
        var soon = DateTime.Now.AddMinutes(30);
        var time = new TextBox { Text = soon.ToString("HH:mm"), Width = 90, HorizontalAlignment = HorizontalAlignment.Left, FlowDirection = FlowDirection.LeftToRight, Padding = new Thickness(6, 4, 6, 4), FontSize = 14 };
        root.Children.Add(time);
        var day = new ComboBox { Margin = new Thickness(0, 10, 0, 0), MinWidth = 180, HorizontalAlignment = HorizontalAlignment.Left };
        foreach (var (v, l) in new[] { ("today", "امروز (یا فردا اگر گذشته)"), ("tomorrow", "فردا"), ("daily", "هر روز"), ("weekly", "هر هفته از امروز") })
            day.Items.Add(new ComboBoxItem { Content = l, Tag = v });
        day.SelectedIndex = 0;
        root.Children.Add(day);
        var error = new TextBlock { Foreground = new SolidColorBrush(Color.FromRgb(0xFB, 0x71, 0x85)), Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap };
        root.Children.Add(error);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
        var ok = StudioUi.Button("افزودن", () =>
        {
            if (string.IsNullOrWhiteSpace(text.Text)) { error.Text = "متن یادآور خالی است."; return; }
            var ts = AutoTheme.AutoThemeModule.ParseTime(time.Text, TimeSpan.MinValue);
            if (ts == TimeSpan.MinValue) { error.Text = "ساعت را به شکل ۱۴:۳۰ بنویس."; return; }
            string kind = (day.SelectedItem as ComboBoxItem)?.Tag as string ?? "today";
            var r = Build(text.Text.Trim(), ts, kind, DateTime.Now);
            var copy = DesktopSettingsStore.Current.Clone();
            copy.Notifications.Reminders.Add(r);
            DesktopSettingsStore.Save(copy);
            added?.Invoke(r);
            w.Close();
        }, "AccentButton");
        buttons.Children.Add(ok);
        buttons.Children.Add(StudioUi.Button("انصراف", w.Close));
        root.Children.Add(buttons);
        w.Content = root;
        w.Loaded += (_, _) => { text.Focus(); w.Activate(); };
        w.Show();
    }

    /// <summary>A reminder for <paramref name="time"/>: "today" rolls to tomorrow when the time has passed.</summary>
    internal static UserReminder Build(string text, TimeSpan time, string kind, DateTime now)
    {
        var at = now.Date + time;
        if (kind == "tomorrow") at = at.AddDays(1);
        else if (at <= now) at = at.AddDays(1);
        return new UserReminder { Text = text, At = at, Repeat = kind is "daily" or "weekly" ? kind : "none" };
    }
}
