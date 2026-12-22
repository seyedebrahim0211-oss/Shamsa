using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Shamsa.Desktop;
using Shamsa.Desktop.Personalize;
using Shamsa.Desktop.Widgets;
using Shamsa.Services;
using Xunit;

namespace Shamsa.Tests;

[Collection("Hub UI")]
public class BackgroundAndWidgetTests
{
    private static BitmapSource Picture(int w = 64, int h = 40)
    {
        var px = new byte[w * h * 4];
        for (int i = 0; i < px.Length; i += 4) { px[i] = (byte)(i % 251); px[i + 1] = 90; px[i + 2] = 200; px[i + 3] = 255; }
        return BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr32, null, px, w * 4);
    }

    private static void Write(BitmapEncoder encoder, string path)
    {
        encoder.Frames.Add(BitmapFrame.Create(Picture()));
        using var fs = File.Create(path);
        encoder.Save(fs);
    }

    private static void InTempData(Action<string> test) => DesktopThemeAndClockTests.RunSta(() =>
    {
        string temp = Directory.CreateTempSubdirectory().FullName, original = AppPaths.DataDir;
        AppPaths.DataDir = temp;
        try { test(temp); }
        finally { AppPaths.DataDir = original; Directory.Delete(temp, true); }
    });

    [Fact]
    public void OnlyFormatsWindowsCannotShowAreConverted() => InTempData(dir =>
    {
        string jpg = Path.Combine(dir, "a.jpg"), png = Path.Combine(dir, "a.png"), gif = Path.Combine(dir, "a.gif"), wrong = Path.Combine(dir, "really-gif.jpg");
        Write(new JpegBitmapEncoder(), jpg); Write(new PngBitmapEncoder(), png); Write(new GifBitmapEncoder(), gif); File.Copy(gif, wrong);
        Assert.Equal(jpg, WallpaperService.PrepareForWindows(jpg));
        Assert.Equal(png, WallpaperService.PrepareForWindows(png));
        foreach (string source in new[] { gif, wrong })
        {
            string made = WallpaperService.PrepareForWindows(source);
            Assert.StartsWith(PersonalizeStore.WallpapersDir, made);
            using (var fs = File.OpenRead(made))
                Assert.IsType<JpegBitmapDecoder>(BitmapDecoder.Create(fs, BitmapCreateOptions.None, BitmapCacheOption.OnLoad));
            Assert.Equal(made, WallpaperService.PrepareForWindows(source)); // converted once
        }
        string broken = Path.Combine(dir, "broken.jpg");
        File.WriteAllText(broken, "not a picture");
        Assert.ThrowsAny<Exception>(() => WallpaperService.PrepareForWindows(broken));
        Assert.Empty(Directory.GetFiles(PersonalizeStore.WallpapersDir, "*.tmp*"));
    });

    [Fact]
    public void DailySlideshowSurvivesRestarts()
    {
        var now = new DateTime(2026, 5, 1, 8, 0, 0, DateTimeKind.Utc);
        var ss = new SlideshowSettings { Enabled = true, IntervalMinutes = 1440 };
        Assert.True(WallpaperService.SlideDue(ss, now));
        ss.LastSlideUtc = now.AddHours(-23);
        Assert.False(WallpaperService.SlideDue(ss, now));
        ss.LastSlideUtc = now.AddHours(-24);
        Assert.True(WallpaperService.SlideDue(ss, now));
    }

    [Fact]
    public void GlassShowsTheRightPartOfTheWallpaper()
    {
        // A 4:3 picture on a 16:9 screen is cropped above and below.
        var all = WidgetGlass.Behind(new Rect(0, 0, 1600, 900), new Rect(0, 0, 1600, 900), 400, 300);
        Assert.Equal(0, all.X, 6); Assert.Equal(1, all.Width, 6);
        Assert.Equal(0.125, all.Y, 6); Assert.Equal(0.75, all.Height, 6);
        // On a second monitor to the left, coordinates start at that monitor.
        var second = WidgetGlass.Behind(new Rect(-1600, 0, 800, 900), new Rect(-1600, 0, 1600, 900), 1600, 900);
        Assert.Equal(0, second.X, 6); Assert.Equal(0.5, second.Width, 6);
    }

    [Fact]
    public void YearProgressFollowsThePersianCalendar()
    {
        var (day, month, year) = WidgetGauges.Progress(new DateTime(2026, 3, 21, 12, 0, 0)); // 1 Farvardin 1405
        Assert.Equal(0.5, day, 3); Assert.Equal(0.5 / 31, month, 3); Assert.True(year < 0.01);
        Assert.True(WidgetGauges.Progress(new DateTime(2026, 3, 20, 23, 0, 0)).Year > 0.99);
    }

    [Fact]
    public void ColourOnlyThemeLeavesTheWindowsTaskbarAlone()
    {
        var s = new DesktopSettings();
        var preset = DesktopThemePresets.All.First(p => p.Id == "ocean");
        DesktopThemePresets.Apply(s, preset, gatherIcons: true, systemIcons: false, appPalette: false, shell: false);
        Assert.Equal(preset.Accent, s.Theme.AccentHex);
        Assert.False(s.HideWindowsTaskbar);
        Assert.False(s.Fences.HideDesktopIcons);
        Assert.Empty(s.Fences.Fences);
    }

    [Fact]
    public void EveryWidgetDrawsOnEverySurface() => InTempData(_ =>
    {
        foreach (var (surface, _) in WidgetGlass.Surfaces)
            foreach (var kind in new[] { "calendar", "prayer", "clock", "poster", "analog", "system", "progress", "note", "world" })
            {
                var s = new DesktopSettings();
                s.Widgets.Surface = surface;
                var p = new WidgetPlacement { Kind = kind };
                var (w, h) = WidgetViews.DefaultSize(kind);
                var frame = WidgetWindow.Frame(WidgetViews.Build(p, s), p, s, new Rect(100, 100, w, h));
                frame.Measure(new Size(w, h));
                frame.Arrange(new Rect(0, 0, w, h));
                Assert.True(frame.ActualWidth > 0);
            }
    });

    private static string Package(string dir, string manifest, params (string Name, byte[] Data)[] files)
    {
        string file = Path.Combine(dir, "t" + Guid.NewGuid().ToString("N") + ".negar");
        using var zip = System.IO.Compression.ZipFile.Open(file, System.IO.Compression.ZipArchiveMode.Create);
        void Add(string name, byte[] data) { using var s = zip.CreateEntry(name).Open(); s.Write(data); }
        Add("theme.json", System.Text.Encoding.UTF8.GetBytes(manifest));
        foreach (var (name, data) in files) Add(name, data);
        return file;
    }

    [Fact]
    public void ThemePackageCannotReachOutsideItsFolder() => InTempData(dir =>
    {
        // The wallpaper and icon point at files that exist, but outside the package: nothing may be copied.
        Write(new JpegBitmapEncoder(), Path.Combine(dir, "private.jpg"));
        var (m, folder) = ThemePackage.Open(Package(dir, "{\"Wallpaper\":\"../../private.jpg\",\"Icons\":{\"thispc\":\"../../private.jpg\"}}"));
        Assert.True(File.Exists(Path.Combine(folder, m.Wallpaper!)));
        ThemePackage.Apply(m, folder, includeDesktopSettings: false);
        Assert.False(Directory.Exists(PersonalizeStore.WallpapersDir));
        Assert.True(!Directory.Exists(PersonalizeStore.IconsDir) || Directory.GetFiles(PersonalizeStore.IconsDir, "*", SearchOption.AllDirectories).Length == 0);

        Assert.Throws<InvalidDataException>(() => ThemePackage.Open(Package(dir, "{}", ("../../evil.txt", new byte[] { 1 }))));
        Assert.Empty(Directory.GetFiles(dir, "evil.txt", SearchOption.AllDirectories));
        // A small zip that unpacks to a huge file is refused and leaves nothing behind.
        int before = Directory.GetDirectories(ThemePackage.ThemesDir).Length;
        Assert.Throws<InvalidDataException>(() => ThemePackage.Open(Package(dir, "{}", ("big.bin", new byte[65 * 1024 * 1024]))));
        Assert.Equal(before, Directory.GetDirectories(ThemePackage.ThemesDir).Length);
    });

    [Fact]
    public void SharedThemesCarryNoPersonalDataAndReplaceNoPrograms() => InTempData(dir =>
    {
        var mine = new DesktopSettings();
        mine.Theme.AccentHex = "#123456";
        mine.Dock.Pinned.Add(@"C:\secret-place\app.exe");
        mine.Widgets.Items.Add(new WidgetPlacement { Kind = "note", Text = "secret-note" });
        mine.Notifications.Reminders.Add(new UserReminder { Text = "secret-reminder" });
        mine.Launcher.History.Add("secret-search");
        DesktopSettingsStore.Save(mine);
        string file = Path.Combine(dir, "share.negar");
        ThemePackage.Export(file, "share");
        using (var zip = System.IO.Compression.ZipFile.OpenRead(file))
        using (var r = new StreamReader(zip.GetEntry("desktop.json")!.Open()))
        {
            string json = r.ReadToEnd();
            Assert.Contains("#123456", json);
            Assert.DoesNotContain("secret", json);
        }

        var stranger = new DesktopSettings();
        stranger.Theme.AccentHex = "#ABCDEF";
        stranger.Dock.Pinned.Add(@"\\evil\share\run.exe");
        stranger.Launcher.WebSearchUrl = "https://evil.example/{0}";
        ThemePackage.CopyLook(stranger, mine);
        Assert.Equal("#ABCDEF", mine.Theme.AccentHex);
        Assert.Contains(@"C:\secret-place\app.exe", mine.Dock.Pinned);
        Assert.DoesNotContain(mine.Dock.Pinned, p => p.Contains("evil"));
        Assert.DoesNotContain("evil", mine.Launcher.WebSearchUrl);
        Assert.Single(mine.Widgets.Items);
    });

    [Theory]
    [InlineData("www.bing.com", true)]
    [InlineData("bing.com", true)]
    [InlineData("evilbing.com", false)]
    [InlineData("bing.com.evil.example", false)]
    public void OnlyBingServesTheDailyPicture(string host, bool allowed) => Assert.Equal(allowed, WallpaperService.IsBing(host));

    /// <summary>Saves the new pages as pictures for a visual check (NEGAR_RENDER_DIR=folder).</summary>
    [Fact]
    public void RenderPages()
    {
        string? output = Environment.GetEnvironmentVariable("NEGAR_RENDER_DIR");
        if (string.IsNullOrEmpty(output)) return;
        InTempData(_ =>
        {
            var application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            try
            {
                application.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/Shamsa;component/Themes/Dark.xaml", UriKind.Relative) });
                ThemeService.Apply(SettingsService.Current);
                void Save(FrameworkElement root, double w, double h, string name)
                {
                    root.Measure(new Size(w, h)); root.Arrange(new Rect(0, 0, w, h)); root.UpdateLayout();
                    application.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                    var bitmap = new RenderTargetBitmap((int)w, (int)h, 96, 96, PixelFormats.Pbgra32);
                    bitmap.Render(root);
                    var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bitmap));
                    using var fs = File.Create(Path.Combine(output, name + ".png")); png.Save(fs);
                }
                foreach (var (page, height) in new[] { ("home", 900), ("background", 1500), ("theme", 1700), ("widgets", 1700) })
                {
                    var view = new DesktopStudioView { FlowDirection = FlowDirection.RightToLeft, FontFamily = DesktopTheme.Font };
                    view.ShowPage(page);
                    var back = new Border { Child = view, Padding = new Thickness(16), FlowDirection = FlowDirection.RightToLeft };
                    back.SetResourceReference(Border.BackgroundProperty, "BgBrush");
                    back.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "TextBrush");
                    Save(new Grid { Children = { back } }, 1000, height, page);
                    view.Release();
                }
                var s = new DesktopSettings();
                var monitor = DesktopDisplay.BoundsDip(s);
                var desktop = new Canvas { Width = monitor.Width, Height = monitor.Height };
                if (WallpaperService.ActiveImage() is { } wall) desktop.Background = new ImageBrush(new BitmapImage(new Uri(wall))) { Stretch = Stretch.UniformToFill };
                double x = 30, y = 30;
                foreach (var (surface, kind) in new[] { ("frost", "calendar"), ("frost", "prayer"), ("frost", "analog"), ("frost", "system"), ("tinted", "poster"), ("tinted", "progress"), ("clear", "clock"), ("clear", "prayer"), ("liquid", "system"), ("frost", "note") })
                {
                    s.Widgets.Surface = surface;
                    var p = new WidgetPlacement { Kind = kind, Text = "خرید نان" };
                    var (w, h) = WidgetViews.DefaultSize(kind);
                    if (x + w > monitor.Width - 20) { x = 30; y += 350; }
                    var frame = WidgetWindow.Frame(WidgetViews.Build(p, s), p, s, new Rect(monitor.X + x, monitor.Y + y, w, h));
                    frame.Width = w; frame.Height = h; frame.FlowDirection = FlowDirection.RightToLeft;
                    System.Windows.Documents.TextElement.SetFontFamily(frame, DesktopTheme.Font);
                    Canvas.SetLeft(frame, x); Canvas.SetTop(frame, y);
                    desktop.Children.Add(frame); x += w + 24;
                }
                Save(desktop, monitor.Width, monitor.Height, "desktop");
            }
            finally { application.Shutdown(); }
        });
    }

    /// <summary>Shows one real widget for a moment (NEGAR_LIVE_WIDGET=picture file): the master switch is off, the numbers must be live.</summary>
    [Fact]
    public void WidgetAppearsWithoutTheFullEnvironment()
    {
        string? output = Environment.GetEnvironmentVariable("NEGAR_LIVE_WIDGET");
        if (string.IsNullOrEmpty(output)) return;
        InTempData(_ =>
        {
            var s = new DesktopSettings { Enabled = false };
            s.Widgets.Enabled = true;
            s.Widgets.Items.Add(new WidgetPlacement { Kind = "system", X = 300, Y = 300, Width = 320, Height = 170 });
            var module = new WidgetsModule();
            try
            {
                module.Apply(s);
                var windows = (System.Collections.IDictionary)typeof(WidgetsModule).GetField("_windows", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(module)!;
                var window = Assert.Single(windows.Values.Cast<Window>());
                Assert.True(window.IsVisible);
                var frame = new System.Windows.Threading.DispatcherFrame();
                var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
                timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
                timer.Start();
                System.Windows.Threading.Dispatcher.PushFrame(frame);
                var root = (FrameworkElement)window.Content;
                var bitmap = new RenderTargetBitmap(320, 170, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(root);
                var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bitmap));
                using (var fs = File.Create(output)) png.Save(fs);
                static IEnumerable<string> Texts(DependencyObject o) => (o is TextBlock t ? new[] { t.Text } : Array.Empty<string>())
                    .Concat(Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(o)).SelectMany(i => Texts(VisualTreeHelper.GetChild(o, i))));
                Assert.Equal(3, Texts(root).Count(t => t.EndsWith("٪")));
            }
            finally { module.Stop(); }
        });
    }

    /// <summary>Changes the real desktop for a moment and puts it back; runs only when asked for by name.</summary>
    [Fact]
    public void RealWallpaperRoundTrip()
    {
        if (Environment.GetEnvironmentVariable("NEGAR_REAL_WALLPAPER") != "1") return;
        InTempData(dir =>
        {
            string before = WallpaperService.CurrentWallpaper();
            var fit = WallpaperService.CurrentFit();
            try
            {
                string gif = Path.Combine(dir, "w.gif");
                Write(new GifBitmapEncoder(), gif);
                WallpaperService.SetStaticWallpaper(gif, WallpaperFit.Fit);
                Assert.EndsWith(".jpg", WallpaperService.CurrentWallpaper());
                Assert.Equal(gif, WallpaperService.ActiveImage());
                Assert.Equal(WallpaperFit.Fit, WallpaperService.CurrentFit());
            }
            finally { WallpaperService.Reset(); }
            Assert.Equal(before, WallpaperService.CurrentWallpaper(), ignoreCase: true);
            Assert.Equal(fit, WallpaperService.CurrentFit());
        });
    }
}
