using System.Text.Json;
using Shamsa.Desktop.Widgets;
using Shamsa.Services;

namespace Shamsa.Desktop.Notifications;

/// <summary>Negarkhaneh's own notices, kept across restarts (last 60) in %LocalAppData%\Shamsa\notifications.json.</summary>
public static class NotificationLog
{
    public sealed record Notice(DateTime Created, string Title, string Body, string Glyph = "");

    private sealed class Data
    {
        public List<Notice> Items { get; set; } = new();
        public DateTime LastSeen { get; set; }
        public DateTime LastOccasionNotice { get; set; }
        public List<string> FiredAdhan { get; set; } = new();
    }

    public const int Max = 60;
    private static readonly object Gate = new();
    private static Data? _data;

    /// <summary>Tests point this at a temporary file.</summary>
    public static string? PathOverride { get; set; }
    private static string FilePath => PathOverride ?? Path.Combine(AppPaths.DataDir, "notifications.json");

    /// <summary>Raised after a notice is added or the log is cleared (any thread).</summary>
    public static event Action? Changed;

    private static Data D
    {
        get
        {
            if (_data != null) return _data;
            try { _data = File.Exists(FilePath) ? JsonSerializer.Deserialize<Data>(File.ReadAllText(FilePath)) : null; }
            catch (Exception ex) { AppLog.Warn("notifications.json unreadable: " + ex.Message); }
            _data ??= new Data();
            _data.Items ??= new(); _data.FiredAdhan ??= new();
            return _data;
        }
    }

    /// <summary>Forget the cached copy (tests).</summary>
    internal static void Reset() { lock (Gate) _data = null; }

    public static void Add(string title, string body, string glyph = "")
    {
        lock (Gate)
        {
            D.Items.Add(new Notice(DateTime.Now, title, body, glyph));
            if (D.Items.Count > Max) D.Items.RemoveRange(0, D.Items.Count - Max);
            Save();
        }
        Changed?.Invoke();
    }

    /// <summary>Newest first.</summary>
    public static Notice[] Items() { lock (Gate) return D.Items.AsEnumerable().Reverse().ToArray(); }

    public static int Unread { get { lock (Gate) return D.Items.Count(n => n.Created > D.LastSeen); } }

    public static void MarkSeen() { lock (Gate) { D.LastSeen = DateTime.Now; Save(); } Changed?.Invoke(); }

    public static void Clear() { lock (Gate) { D.Items.Clear(); Save(); } Changed?.Invoke(); }

    internal static DateTime LastOccasionNotice
    {
        get { lock (Gate) return D.LastOccasionNotice; }
        set { lock (Gate) { D.LastOccasionNotice = value; Save(); } }
    }

    /// <summary>Remembers an azan notice key so it is shown once (also across a restart).</summary>
    internal static bool TryMarkAdhan(string key)
    {
        lock (Gate)
        {
            if (D.FiredAdhan.Contains(key)) return false;
            D.FiredAdhan.Add(key);
            if (D.FiredAdhan.Count > 20) D.FiredAdhan.RemoveRange(0, D.FiredAdhan.Count - 20);
            Save();
            return true;
        }
    }

    private static void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            string tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(D));
            File.Move(tmp, FilePath, overwrite: true);
        }
        catch (Exception ex) { AppLog.Warn("Saving notifications.json failed: " + ex.Message); }
    }
}

/// <summary>Pure helpers of the notification center (tested).</summary>
public static class NotificationLogic
{
    /// <summary>A reminder is due when its time has come and it has not fired yet.</summary>
    public static bool IsDue(UserReminder r, DateTime now) => !r.Fired && r.At <= now;

    /// <summary>After firing: repeating reminders move to their next future time, one-off ones are marked fired.</summary>
    public static void AfterFire(UserReminder r, DateTime now)
    {
        var step = r.Repeat switch { "daily" => TimeSpan.FromDays(1), "weekly" => TimeSpan.FromDays(7), _ => TimeSpan.Zero };
        if (step == TimeSpan.Zero) { r.Fired = true; return; }
        while (r.At <= now) r.At += step;
        r.Fired = false;
    }

    /// <summary>Reminders still to come, soonest first.</summary>
    public static List<UserReminder> Upcoming(IEnumerable<UserReminder> list, DateTime now) =>
        list.Where(r => !r.Fired).OrderBy(r => r.At).ToList();

    /// <summary>Holidays and occasions from <paramref name="from"/> for <paramref name="days"/> days (today included).</summary>
    public static List<(DateTime Date, PersianHolidays.Occasion Occasion)> UpcomingOccasions(DateTime from, int days)
    {
        var list = new List<(DateTime, PersianHolidays.Occasion)>();
        for (int i = 0; i < days; i++)
        {
            var d = from.Date.AddDays(i);
            foreach (var o in PersianHolidays.For(d)) list.Add((d, o));
        }
        return list;
    }

    /// <summary>
    /// Which azan notice is due: "early" (within <paramref name="lead"/> minutes before) or "now" (the azan began less than
    /// two minutes ago), with a key unique per azan; null when nothing is due.
    /// </summary>
    public static (string Kind, string Key, string Name, DateTime At)? AdhanDue(
        (string Name, DateTime At, TimeSpan Remaining)? next, (string Name, DateTime At, TimeSpan Ago)? previous, int lead, bool atAdhan)
    {
        if (atAdhan && previous is { } p && p.Ago >= TimeSpan.Zero && p.Ago <= TimeSpan.FromMinutes(2))
            return ("now", "now|" + p.Name + "|" + p.At.ToString("yyyyMMddHHmm"), p.Name, p.At);
        if (lead > 0 && next is { } n && n.Remaining > TimeSpan.FromMinutes(1) && n.Remaining <= TimeSpan.FromMinutes(lead))
            return ("early", "early|" + n.Name + "|" + n.At.ToString("yyyyMMddHHmm"), n.Name, n.At);
        return null;
    }

    /// <summary>«امروز ۱۴:۳۰» / «فردا ۰۸:۰۰» / «۳ آذر ۰۹:۰۰», with «هر روز» / «هر هفته» for repeats.</summary>
    public static string When(UserReminder r, DateTime now)
    {
        string time = DesktopTheme.Digits(r.At.ToString("HH:mm"), true);
        string day = r.At.Date == now.Date ? "امروز" : r.At.Date == now.Date.AddDays(1) ? "فردا" : TopBar.PersianDate.Short(r.At, true);
        string rep = r.Repeat switch { "daily" => " · هر روز", "weekly" => " · هر هفته", _ => "" };
        return $"{day} {time}{rep}";
    }
}
