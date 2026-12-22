using System.IO.Compression;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using StudioUi = Shamsa.Desktop.ControlCenter.StudioUi;
using Shamsa.Services;

namespace Shamsa.Desktop.Personalize;

/// <summary>
/// «تم‌های من»: the user's own theme gallery. A theme is a .negar package (see <see cref="ThemePackage"/>) made from the
/// current look — wallpaper, accent, glass tint, corner radius, icon style, font — kept in %LocalAppData%\Shamsa\mythemes.
/// Themes can be applied, exported to share and imported from a friend's .negar file. Applying one changes only the look:
/// dock pins, widgets, groups and the rest of desktop.json stay as they are.
/// </summary>
public static class MyThemes
{
    public sealed record Info(string Name, string File, string AccentHex, string TintHex, string? IconStyle, DateTime Created, BitmapSource? Thumb);

    /// <summary>Tests point this at a temporary folder.</summary>
    public static string? DirOverride { get; set; }
    public static string Dir => DirOverride ?? Path.Combine(AppPaths.DataDir, "mythemes");
    private static string CacheDir => Path.Combine(Dir, ".open");

    /// <summary>A file-system-safe gallery name (Persian letters kept).</summary>
    public static string SafeName(string name)
    {
        var bad = Path.GetInvalidFileNameChars();
        var s = new string((name ?? "").Trim().Select(c => bad.Contains(c) || c == '.' ? ' ' : c).ToArray());
        s = string.Join(" ", s.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (s.Length > 48) s = s[..48].Trim();
        return s.Length == 0 ? "تم من" : s;
    }

    public static string PathOf(string name) => Path.Combine(Dir, SafeName(name) + ThemePackage.Extension);

    /// <summary>Copies only the look of a theme into <paramref name="target"/>; everything else is kept.</summary>
    public static void ApplyLook(DesktopSettings target, DesktopSettings source)
    {
        var t = target.Theme; var f = source.Theme;
        t.AccentHex = f.AccentHex; t.GlassTintHex = f.GlassTintHex; t.GlassOpacity = f.GlassOpacity;
        t.CornerRadius = f.CornerRadius; t.UseAcrylic = f.UseAcrylic; t.ShowBorders = f.ShowBorders;
        target.Fences.IconStyle = source.Fences.IconStyle;
        target.Fences.BareIcons = source.Fences.BareIcons;
        target.Fences.FollowTheme = source.Fences.FollowTheme;
        target.UiFontFamily = source.UiFontFamily;
        target.MatchWindowBorders = source.MatchWindowBorders;
        target.TopBar.Islands = source.TopBar.Islands;
        target.ThemePresetId = null;
    }

    /// <summary>Saves the current look as a gallery theme (overwrites a theme with the same name).</summary>
    public static string SaveCurrent(string name, DesktopSettings current)
    {
        Directory.CreateDirectory(Dir);
        string target = PathOf(name);
        string tmpJson = Path.Combine(Path.GetTempPath(), "negar-theme-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            File.WriteAllText(tmpJson, JsonSerializer.Serialize(current, DesktopSettingsStore.Json));
            ThemePackage.Export(target, SafeName(name), tmpJson);
        }
        finally { try { File.Delete(tmpJson); } catch { } }
        Forget(SafeName(name));
        return target;
    }

    /// <summary>Gallery entries, newest first (colours read from the package without extracting it).</summary>
    public static List<Info> List(bool thumbnails = true)
    {
        var list = new List<Info>();
        if (!Directory.Exists(Dir)) return list;
        foreach (var file in Directory.EnumerateFiles(Dir, "*" + ThemePackage.Extension))
        {
            try { list.Add(Read(file, thumbnails)); }
            catch (Exception ex) { AppLog.Warn($"Theme {Path.GetFileName(file)}: {ex.Message}"); }
        }
        return list.OrderByDescending(i => i.Created).ToList();
    }

    public static IEnumerable<string> Names() =>
        Directory.Exists(Dir) ? Directory.EnumerateFiles(Dir, "*" + ThemePackage.Extension).Select(Path.GetFileNameWithoutExtension).OfType<string>().OrderBy(x => x) : Enumerable.Empty<string>();

    private static Info Read(string file, bool thumbnails)
    {
        using var zip = ZipFile.OpenRead(file);
        ThemeManifest? m = null;
        DesktopSettings? d = null;
        BitmapSource? thumb = null;
        if (zip.GetEntry("theme.json") is { } tj && tj.Length < 1024 * 1024)
            using (var r = new StreamReader(tj.Open())) m = JsonSerializer.Deserialize<ThemeManifest>(r.ReadToEnd(), new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        if (zip.GetEntry("desktop.json") is { } dj && dj.Length < 4 * 1024 * 1024)
            using (var r = new StreamReader(dj.Open())) d = JsonSerializer.Deserialize<DesktopSettings>(r.ReadToEnd(), DesktopSettingsStore.Json);
        if (thumbnails && m?.Wallpaper != null && zip.GetEntry(m.Wallpaper) is { } wp && wp.Length < 64L * 1024 * 1024)
        {
            try
            {
                using var ms = new MemoryStream();
                using (var s = wp.Open())
                {
                    var buffer = new byte[81920];
                    for (int n; (n = s.Read(buffer)) > 0; ms.Write(buffer, 0, n))
                        if (ms.Length > 64L * 1024 * 1024) throw new InvalidDataException("wallpaper too large");
                }
                ms.Position = 0;
                var bi = new BitmapImage();
                bi.BeginInit(); bi.CacheOption = BitmapCacheOption.OnLoad; bi.DecodePixelWidth = 220; bi.StreamSource = ms; bi.EndInit(); bi.Freeze();
                thumb = bi;
            }
            catch { }
        }
        string name = Path.GetFileNameWithoutExtension(file);
        return new Info(name, file, d?.Theme.AccentHex ?? m?.AccentHex ?? "#14B8A6", d?.Theme.GlassTintHex ?? "#0B1324", d?.Fences.IconStyle, File.GetLastWriteTime(file), thumb);
    }

    // Opened packages are extracted once per session (virtual desktops switch back and forth often).
    private static readonly Dictionary<string, (ThemeManifest M, string Folder)> Opened = new(StringComparer.OrdinalIgnoreCase);

    private static void Forget(string name)
    {
        if (!Opened.Remove(name, out var o)) return;
        try { Directory.Delete(o.Folder, true); } catch { }
    }

    /// <summary>Applies a gallery theme: wallpaper (optional), Windows accent and the Negarkhaneh look. Returns errors (empty = ok).</summary>
    public static List<string> Apply(string name, bool includeWallpaper = true)
    {
        string file = PathOf(name);
        if (!File.Exists(file)) return new List<string> { $"تم «{name}» پیدا نشد." };
        if (!Opened.TryGetValue(SafeName(name), out var opened) || !Directory.Exists(opened.Folder))
        {
            Directory.CreateDirectory(CacheDir);
            opened = ThemePackage.Open(file, CacheDir);
            Opened[SafeName(name)] = opened;
        }
        var m = opened.M;
        if (!includeWallpaper) m = new ThemeManifest
        {
            Name = m.Name, AccentHex = m.AccentHex, Transparency = m.Transparency, AccentOnTaskbar = m.AccentOnTaskbar,
            AccentOnTitleBars = m.AccentOnTitleBars, HasDesktopSettings = m.HasDesktopSettings
        };
        return ThemePackage.Apply(m, opened.Folder, includeDesktopSettings: true, applyDesktop: theme =>
        {
            var s = DesktopSettingsStore.Current.Clone();
            ApplyLook(s, theme);
            DesktopSettingsStore.Save(s);
        });
    }

    /// <summary>Copies a .negar file into the gallery (validated: must contain theme.json). Returns the gallery name.</summary>
    public static string Import(string package)
    {
        using (var zip = ZipFile.OpenRead(package))
        {
            if (zip.GetEntry("theme.json") == null) throw new InvalidDataException("این فایل بسته تم نگارخانه نیست (theme.json ندارد).");
            if (zip.Entries.Count > 200) throw new InvalidDataException("بسته تم بیش از حد فایل دارد.");
        }
        Directory.CreateDirectory(Dir);
        string name = SafeName(Path.GetFileNameWithoutExtension(package));
        string target = PathOf(name);
        for (int i = 2; File.Exists(target); i++) target = PathOf(name + " " + i);
        File.Copy(package, target);
        return Path.GetFileNameWithoutExtension(target);
    }

    public static void Delete(string name)
    {
        Forget(SafeName(name));
        try { File.Delete(PathOf(name)); } catch (Exception ex) { AppLog.Warn("Delete theme: " + ex.Message); }
    }

    // ------------------------------------------------------------------ studio page «تم‌های من»

    public static UIElement BuildStudioPage(DesktopSettings s, Action changed, Action<string> status, Action rebuild, Action flush)
    {
        var page = new StackPanel();

        var make = StudioUi.Card(page, "ساخت تم از ظاهر فعلی", "تصویر زمینه، رنگ تأکیدی، رنگ و شفافیت شیشه، گردی گوشه‌ها، سبک آیکون گروه‌ها و فونت فعلی با یک نام در گالری ذخیره می‌شود. پیش از ذخیره، ظاهر را در «ظاهر و فونت» و «شخصی‌سازی ویندوز» تنظیم کن.");
        var mb = StudioUi.Body(make);
        var swatch = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
        swatch.Children.Add(Swatch(s.Theme.AccentHex, "رنگ تأکیدی")); swatch.Children.Add(Swatch(s.Theme.GlassTintHex, "رنگ شیشه"));
        swatch.Children.Add(new TextBlock { Text = DesktopTheme.Digits($"  شیشه {s.Theme.GlassOpacity}٪ · گوشه {s.Theme.CornerRadius} · آیکون «{Fences.FenceIconArt.Styles.FirstOrDefault(x => x.Id == s.Fences.IconStyle).Name ?? s.Fences.IconStyle}»", true), Foreground = DesktopTheme.MutedBrush, VerticalAlignment = VerticalAlignment.Center });
        mb.Children.Add(swatch);
        string newName = "تم من " + DesktopTheme.Digits(TopBar.PersianDate.Short(DateTime.Now, false), true);
        var nameBox = StudioUi.Text(newName, v => newName = v, () => { }, ltr: false, width: 240);
        mb.Children.Add(StudioUi.Labeled("نام تم", nameBox));
        mb.Children.Add(StudioUi.Button("ذخیره در گالری", () =>
        {
            flush();
            bool exists = File.Exists(PathOf(newName));
            SaveCurrent(newName, DesktopSettingsStore.Current);
            status(exists ? $"تم «{SafeName(newName)}» به‌روز شد ✓" : $"تم «{SafeName(newName)}» در گالری ذخیره شد ✓");
            rebuild();
        }, "AccentButton"));

        var gal = StudioUi.Card(page, "گالری تم‌های من", "اعمال: فقط ظاهر عوض می‌شود (پین‌های داک، ویجت‌ها و گروه‌ها دست نمی‌خورند). خروجی: فایل ‎.negar‎ برای اشتراک با دیگران.");
        var gb = StudioUi.Body(gal);
        var top = new StackPanel { Orientation = Orientation.Horizontal };
        top.Children.Add(StudioUi.Button("وارد کردن فایل ‎.negar‎…", () =>
        {
            var dlg = new OpenFileDialog { Filter = "تم نگارخانه|*.negar", Multiselect = true };
            if (dlg.ShowDialog() != true) return;
            var names = new List<string>();
            foreach (var f in dlg.FileNames)
            {
                try { names.Add(Import(f)); }
                catch (Exception ex) { status("وارد نشد: " + ex.Message); }
            }
            if (names.Count > 0) { status("به گالری اضافه شد: " + string.Join("، ", names)); rebuild(); }
        }));
        top.Children.Add(StudioUi.Button("باز کردن پوشهٔ گالری", () =>
        {
            Directory.CreateDirectory(Dir);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{Dir}\"") { UseShellExecute = true });
        }));
        gb.Children.Add(top);

        var themes = List();
        if (themes.Count == 0) gb.Children.Add(StudioUi.Muted("هنوز تمی نساخته‌ای. بالا یک نام بده و «ذخیره در گالری» را بزن."));
        var wrap = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        foreach (var t in themes)
        {
            var card = new StackPanel { Width = 220 };
            var thumb = new Border { Height = 118, CornerRadius = new CornerRadius(10), ClipToBounds = true, Background = new SolidColorBrush(DesktopTheme.ParseColor(t.TintHex, Colors.Black)) };
            var inner = new Grid();
            if (t.Thumb != null) inner.Children.Add(new Image { Source = t.Thumb, Stretch = Stretch.UniformToFill });
            var bar = new Border
            {
                VerticalAlignment = VerticalAlignment.Bottom, Height = 22, Margin = new Thickness(10, 0, 10, 8), CornerRadius = new CornerRadius(8),
                Background = new SolidColorBrush(WithAlpha(DesktopTheme.ParseColor(t.TintHex, Colors.Black), 200)),
                Child = new Border { Width = 26, Height = 8, CornerRadius = new CornerRadius(4), Background = new SolidColorBrush(DesktopTheme.ParseColor(t.AccentHex, Colors.Teal)) }
            };
            inner.Children.Add(bar);
            thumb.Child = inner;
            card.Children.Add(thumb);
            card.Children.Add(new TextBlock { Text = t.Name, FontWeight = FontWeights.SemiBold, Foreground = DesktopTheme.TextBrush, Margin = new Thickness(2, 6, 2, 2), TextTrimming = TextTrimming.CharacterEllipsis });
            var actions = new WrapPanel();
            string name = t.Name;
            actions.Children.Add(StudioUi.Button("اعمال", () =>
            {
                flush();
                var errors = Apply(name);
                status(errors.Count == 0 ? $"تم «{name}» اعمال شد ✓" : "اعمال شد با خطا: " + string.Join(" | ", errors));
                rebuild();
            }, "AccentButton"));
            actions.Children.Add(StudioUi.Button("خروجی", () =>
            {
                var dlg = new SaveFileDialog { Filter = "تم نگارخانه|*.negar", FileName = name + ThemePackage.Extension };
                if (dlg.ShowDialog() == true) { File.Copy(PathOf(name), dlg.FileName, true); status("ذخیره شد: " + dlg.FileName); }
            }));
            actions.Children.Add(StudioUi.Button("حذف", () =>
            {
                if (MessageBox.Show($"تم «{name}» از گالری حذف شود؟", "تم‌های من", MessageBoxButton.YesNo, MessageBoxImage.Question,
                        MessageBoxResult.No, MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign) != MessageBoxResult.Yes) return;
                Delete(name); status($"تم «{name}» حذف شد."); rebuild();
            }));
            card.Children.Add(actions);
            wrap.Children.Add(new Border { Child = card, Margin = new Thickness(0, 0, 12, 12) });
        }
        gb.Children.Add(wrap);

        var share = StudioUi.Card(page, "اشتراک‌گذاری");
        StudioUi.Body(share).Children.Add(StudioUi.Muted("فایل ‎.negar‎ را با پیام‌رسان یا ایمیل بفرست؛ گیرنده با «وارد کردن فایل ‎.negar‎» آن را به گالری خودش اضافه می‌کند. فروشگاه آنلاین تم هنوز در دسترس نیست."));
        return page;
    }

    private static Border Swatch(string hex, string tip) => new()
    {
        Width = 26, Height = 26, CornerRadius = new CornerRadius(13), Margin = new Thickness(0, 0, 6, 0), ToolTip = tip + " " + hex,
        Background = new SolidColorBrush(DesktopTheme.ParseColor(hex, Colors.Gray)), BorderBrush = DesktopTheme.BorderBrush(new DesktopSettings()), BorderThickness = new Thickness(1)
    };

    private static Color WithAlpha(Color c, byte a) { c.A = a; return c; }
}
