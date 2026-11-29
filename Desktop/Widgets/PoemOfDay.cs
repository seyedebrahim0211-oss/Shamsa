using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Shamsa.Services;

namespace Shamsa.Desktop.Widgets;

/// <summary>
/// «شعر روز»: one poem a day, read from the honarmardomi.ir WordPress site (category «ادبیات و شعر», REST API,
/// no key) and cached for 12 hours; when the site has no poems or is unreachable, a built-in set of classical
/// (public-domain) verses is used. The same poem is shown all day.
/// </summary>
public static class PoemOfDay
{
    public const string Site = "https://honarmardomi.ir";
    /// <summary>WordPress REST: posts of category 40 «ادبیات و شعر».</summary>
    public const string DefaultSource = Site + "/wp-json/wp/v2/posts?categories=40&per_page=30&_fields=title,content,link";

    public sealed record Poem(string Title, string Poet, string[] Lines, string? Link = null, bool Online = false);

    private sealed class Cache
    {
        public string Source { get; set; } = "";
        public DateTime FetchedUtc { get; set; }
        public List<Poem> Poems { get; set; } = new();
    }

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(12) };
    private static string CacheFile => Path.Combine(AppPaths.DataDir, "poems-cache.json");
    private static Cache? _cache;

    static PoemOfDay() => Http.DefaultRequestHeaders.UserAgent.ParseAdd("Negarkhaneh-Desktop/3");

    /// <summary>Classical verses (centuries old, public domain) used when the site has none.</summary>
    public static readonly Poem[] BuiltIn =
    {
        new("غزل", "حافظ", new[] { "الا یا ایها الساقی ادر کأساً و ناولها", "که عشق آسان نمود اول ولی افتاد مشکل‌ها" }),
        new("گلستان", "سعدی", new[] { "بنی‌آدم اعضای یک پیکرند", "که در آفرینش ز یک گوهرند", "چو عضوی به درد آورد روزگار", "دگر عضوها را نماند قرار" }),
        new("شاهنامه", "فردوسی", new[] { "توانا بود هر که دانا بود", "ز دانش دل پیر برنا بود" }),
        new("رباعی", "خیام", new[] { "این قافلهٔ عمر عجب می‌گذرد", "دریاب دمی که با طرب می‌گذرد", "ساقی غم فردای حریفان چه خوری", "پیش آر پیاله را که شب می‌گذرد" }),
        new("مثنوی معنوی", "مولوی", new[] { "بشنو این نی چون شکایت می‌کند", "از جدایی‌ها حکایت می‌کند" }),
        new("غزل", "حافظ", new[] { "یوسف گم‌گشته بازآید به کنعان غم مخور", "کلبهٔ احزان شود روزی گلستان غم مخور" }),
        new("غزل", "سعدی", new[] { "به جهان خرم از آنم که جهان خرم از اوست", "عاشقم بر همه عالم که همه عالم از اوست" }),
        new("شاهنامه", "فردوسی", new[] { "بسی رنج بردم در این سال سی", "عجم زنده کردم بدین پارسی" }),
        new("غزل", "حافظ", new[] { "صبا به لطف بگو آن غزال رعنا را", "که سر به کوه و بیابان تو داده‌ای ما را" }),
        new("دیوان شمس", "مولوی", new[] { "این خانه که پیوسته در او بانگ چغانه‌ست", "از خواجه بپرسید که این خانه چه خانه‌ست" }),
        new("غزل", "حافظ", new[] { "دوش دیدم که ملائک در میخانه زدند", "گل آدم بسرشتند و به پیمانه زدند" }),
        new("رباعی", "خیام", new[] { "از دی که گذشت هیچ از او یاد مکن", "فردا که نیامده‌ست فریاد مکن", "بر نامده و گذشته بنیاد مکن", "حالی خوش باش و عمر بر باد مکن" }),
        new("قصیده", "رودکی", new[] { "بوی جوی مولیان آید همی", "یاد یار مهربان آید همی" }),
        new("غزل", "حافظ", new[] { "در ازل پرتو حسنت ز تجلی دم زد", "عشق پیدا شد و آتش به همه عالم زد" }),
    };

    /// <summary>Same poem all day: day number modulo the list.</summary>
    public static Poem PickForDay(IReadOnlyList<Poem> poems, DateTime date)
    {
        var list = poems.Count > 0 ? poems : BuiltIn;
        int day = (int)(date.Date - new DateTime(2020, 1, 1)).TotalDays;
        return list[((day % list.Count) + list.Count) % list.Count];
    }

    /// <summary>Poems from a WordPress REST answer (array of posts with title.rendered / content.rendered / link).</summary>
    public static List<Poem> ParseWordPress(string json)
    {
        var list = new List<Poem>();
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return list;
        foreach (var post in doc.RootElement.EnumerateArray())
        {
            string title = post.TryGetProperty("title", out var t) && t.TryGetProperty("rendered", out var tr) ? HtmlToText(tr.GetString() ?? "").Trim() : "";
            string html = post.TryGetProperty("content", out var c) && c.TryGetProperty("rendered", out var cr) ? cr.GetString() ?? "" : "";
            string? link = post.TryGetProperty("link", out var l) ? l.GetString() : null;
            var lines = HtmlToText(html).Split('\n').Select(x => x.Trim()).Where(x => x.Length > 0).ToArray();
            if (lines.Length == 0) continue;
            // A poem post: short lines. Long prose (news) is skipped.
            if (lines.Average(x => x.Length) > 90 || lines.Length > 40) continue;
            string poet = "";
            if (lines.Length > 2 && (lines[^1].StartsWith("شاعر") || lines[^1].StartsWith("سروده")))
            { poet = lines[^1].Split(':', '：').Last().Trim(); lines = lines[..^1]; }
            list.Add(new Poem(string.IsNullOrWhiteSpace(title) ? "شعر" : title, poet, lines, link, true));
        }
        return list;
    }

    /// <summary>HTML → text: one line per paragraph or &lt;br&gt;, tags removed, entities decoded.</summary>
    public static string HtmlToText(string html)
    {
        string s = Regex.Replace(html, @"<\s*br\s*/?\s*>", "\n", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"</\s*(p|div|h\d|li|blockquote)\s*>", "\n", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"<(script|style)[^>]*>.*?</\1>", "", RegexOptions.IgnoreCase | RegexOptions.Singleline);
        s = Regex.Replace(s, "<[^>]+>", "");
        s = WebUtility.HtmlDecode(s).Replace(' ', ' ').Replace("\r", "");
        return Regex.Replace(s, "\n{2,}", "\n").Trim();
    }

    /// <summary>Today's poem (from the cache or the built-in set). Never blocks on the network.</summary>
    public static Poem Today(PoemSettings p)
    {
        var c = LoadCache();
        var online = p.Online && c != null && c.Source == p.SourceUrl ? c.Poems : new List<Poem>();
        return PickForDay(online, DateTime.Today);
    }

    /// <summary>Fetches the site's poems when the cache is older than 12 hours. Returns true when the list changed.</summary>
    public static async Task<bool> RefreshAsync(PoemSettings p, bool force = false)
    {
        if (!p.Online) return false;
        var c = LoadCache();
        if (!force && c != null && c.Source == p.SourceUrl && DateTime.UtcNow - c.FetchedUtc < TimeSpan.FromHours(12)) return false;
        try
        {
            string json = await Http.GetStringAsync(p.SourceUrl).ConfigureAwait(false);
            var poems = ParseWordPress(json);
            var fresh = new Cache { Source = p.SourceUrl, FetchedUtc = DateTime.UtcNow, Poems = poems };
            bool changed = c == null || c.Poems.Count != poems.Count || c.Source != p.SourceUrl;
            _cache = fresh;
            Directory.CreateDirectory(AppPaths.DataDir);
            File.WriteAllText(CacheFile, JsonSerializer.Serialize(fresh));
            return changed;
        }
        catch (Exception ex)
        {
            AppLog.Warn("Poem of the day fetch: " + ex.Message);
            return false;
        }
    }

    /// <summary>Number of poems the site gave at the last fetch (null = never fetched).</summary>
    public static int? CachedCount(PoemSettings p) { var c = LoadCache(); return c != null && c.Source == p.SourceUrl ? c.Poems.Count : null; }

    private static Cache? LoadCache()
    {
        if (_cache != null) return _cache;
        try { return _cache = File.Exists(CacheFile) ? JsonSerializer.Deserialize<Cache>(File.ReadAllText(CacheFile)) : null; }
        catch { return null; }
    }

    // ------------------------------------------------------------------ widget

    internal sealed class PoemWidget : StackPanel
    {
        private readonly DesktopSettings _s;
        private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMinutes(20) };
        private DateTime _shown;

        public PoemWidget(DesktopSettings s)
        {
            _s = s;
            VerticalAlignment = VerticalAlignment.Center;
            _timer.Tick += (_, _) => Update();
            GameMode.GameModeModule.BindTimer(this, _timer, onResume: Update);
            Render();
        }

        private async void Update()
        {
            if (_shown != DateTime.Today) Render();
            if (await RefreshAsync(_s.Poem)) await Dispatcher.InvokeAsync(Render);
        }

        private void Render()
        {
            _shown = DateTime.Today;
            Children.Clear();
            var poem = Today(_s.Poem);
            var head = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            head.Children.Add(WidgetViews.Glyph("", 14, DesktopTheme.AccentBrush(_s)));
            head.Children.Add(WidgetViews.Text("  شعر روز", 13, FontWeights.SemiBold, DesktopTheme.MutedBrush));
            Children.Add(head);
            var verses = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            foreach (var line in poem.Lines.Take(12))
            {
                var t = WidgetViews.Text(line, 15.5, FontWeights.Medium);
                t.TextAlignment = TextAlignment.Center;
                t.Margin = new Thickness(0, 2, 0, 2);
                verses.Children.Add(t);
            }
            Children.Add(verses);
            string by = string.IsNullOrWhiteSpace(poem.Poet) ? poem.Title : $"{poem.Poet} · {poem.Title}";
            var foot = WidgetViews.Text("— " + by + (poem.Online ? "  (هنر مردمی)" : ""), 11.5, brush: DesktopTheme.MutedBrush);
            foot.TextAlignment = TextAlignment.Left;
            foot.Margin = new Thickness(0, 8, 0, 0);
            if (poem.Link != null && Uri.TryCreate(poem.Link, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps)
            {
                foot.Cursor = System.Windows.Input.Cursors.Hand;
                foot.ToolTip = "باز کردن در سایت";
                foot.MouseLeftButtonUp += (_, e) => { e.Handled = true; try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(u.AbsoluteUri) { UseShellExecute = true }); } catch { } };
            }
            Children.Add(foot);
        }
    }

    // ------------------------------------------------------------------ studio page

    public static UIElement BuildStudioPage(DesktopSettings s, Action changed)
    {
        var page = new StackPanel();
        var p = s.Poem;
        var card = ControlCenter.StudioUi.Card(page, "شعر روز", "هر روز یک شعر روی دسکتاپ. شعرها از دستهٔ «ادبیات و شعر» سایت هنر مردمی (honarmardomi.ir) خوانده می‌شوند و اگر سایت شعری نداشته باشد یا در دسترس نباشد، از مجموعهٔ کلاسیک داخلی (حافظ، سعدی، فردوسی، مولوی، خیام، رودکی) استفاده می‌شود.");
        var body = ControlCenter.StudioUi.Body(card);
        bool has = s.Widgets.Items.Any(w => w.Kind == "poem");
        body.Children.Add(ControlCenter.StudioUi.Button(has ? "ویجت شعر روز روی دسکتاپ هست ✓" : "افزودن ویجت شعر روز به دسکتاپ", () =>
        {
            if (s.Widgets.Items.Any(w => w.Kind == "poem")) return;
            var (w, h) = WidgetViews.DefaultSize("poem");
            s.Widgets.Items.Add(new WidgetPlacement { Kind = "poem", X = 120, Y = 420, Width = w, Height = h });
            s.Widgets.Enabled = true;
            changed();
        }, "AccentButton"));
        body.Children.Add(ControlCenter.StudioUi.Toggle("خواندن شعر از سایت هنر مردمی", "هر ۱۲ ساعت یک درخواست به honarmardomi.ir؛ هیچ اطلاعاتی از شما فرستاده نمی‌شود.", p.Online, v => p.Online = v, changed));
        body.Children.Add(ControlCenter.StudioUi.Labeled("نشانی منبع (REST وردپرس)", ControlCenter.StudioUi.Text(p.SourceUrl, v => p.SourceUrl = v.Trim(), changed, ltr: true, width: 420)));
        var status = ControlCenter.StudioUi.Muted("");
        void ShowStatus()
        {
            int? n = CachedCount(p);
            status.Text = !p.Online ? "خواندن آنلاین خاموش است؛ شعرهای داخلی نمایش داده می‌شوند."
                : n == null ? "هنوز از سایت خوانده نشده است."
                : n == 0 ? "سایت فعلاً در دستهٔ «ادبیات و شعر» شعری ندارد؛ شعرهای داخلی نمایش داده می‌شوند."
                : DesktopTheme.Digits($"{n} شعر از سایت دریافت شد.", true);
        }
        ShowStatus();
        body.Children.Add(status);
        body.Children.Add(ControlCenter.StudioUi.Button("دریافت دوباره از سایت", async () =>
        {
            status.Text = "در حال دریافت…";
            await RefreshAsync(p, force: true);
            ShowStatus();
        }));
        var today = Today(p);
        var preview = ControlCenter.StudioUi.Card(page, "شعر امروز");
        var pb = ControlCenter.StudioUi.Body(preview);
        foreach (var line in today.Lines) pb.Children.Add(new TextBlock { Text = line, FontSize = 15, Foreground = DesktopTheme.TextBrush, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 2, 0, 2) });
        pb.Children.Add(ControlCenter.StudioUi.Muted("— " + (string.IsNullOrWhiteSpace(today.Poet) ? today.Title : today.Poet + " · " + today.Title)));
        return page;
    }
}
