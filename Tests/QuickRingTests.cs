using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Shamsa.Desktop;
using Shamsa.Desktop.Widgets;
using Shamsa.Services;
using Shamsa.Services.Transfer;
using Shamsa.Views;
using Xunit;

namespace Shamsa.Tests;

[Collection("Hub UI")]
public class QuickRingTests
{
    private static List<QuickApp> Many(int n) => Enumerable.Range(0, n).Select(i => new QuickApp { Name = "app" + i, Target = "ms-settings:" + i }).ToList();

    [Fact]
    public void RingsPageAndOfferToAdd()
    {
        Assert.Equal(1, QuickApps.PageCount(0));
        Assert.Equal(QuickApps.AddAction, Assert.Single(QuickApps.AppsFace(Many(0), 0).Items).Action);
        Assert.Equal(8, QuickApps.AppsFace(Many(7), 0).Items.Count);
        var full = QuickApps.AppsFace(Many(10), 0);
        Assert.Equal(8, full.Items.Count);
        Assert.DoesNotContain(full.Items, i => i.Action == QuickApps.AddAction);
        var second = QuickApps.AppsFace(Many(10), 1);
        Assert.Equal(new[] { "quick:8", "quick:9", QuickApps.AddAction }, second.Items.Select(i => i.Action));
        Assert.All(QuickApps.Defaults(), a => Assert.True(a.Target.Contains(':') || File.Exists(a.Target)));
        Assert.True(QuickApps.Defaults().Count is >= 5 and < 8);
    }

    [Fact]
    public void DamagedEntriesAreDropped()
    {
        var clean = QuickApps.Clean(new[] { new QuickApp { Name = "x" }, new QuickApp { Target = @"C:\\tools\\my app.exe", Icon = " " }, new QuickApp { Target = "https://www.example.com/a" } });
        Assert.Equal(new[] { "my app", "example.com" }, clean.Select(a => a.Name));
        Assert.Null(clean[0].Icon);
        Assert.Equal(QuickApps.MaxApps, QuickApps.Clean(Many(90)).Count);
    }

    [Fact]
    public void UnknownStylesFallBackAndEveryShapeHasAnArea()
    {
        Assert.Equal("negar", DonutLook.Style("nope").Id);
        Assert.Equal("circle", DonutLook.Shape(null));
        foreach (var (id, _) in DonutLook.Shapes.Where(s => s.Id != "wedge")) Assert.True(DonutLook.Geometry(id, 80).GetArea() > 80 * 80 * .6, id);
        for (int n = 1; n <= 8; n++) Assert.True(DonutLook.Wedge(0, n, 180, 65, 160).GetArea() > 5000);
        // the label stays readable on every hover colour
        foreach (var style in DonutLook.Styles)
            foreach (var accent in new[] { "", "#FFFFFF", "#FFFF00", "#000000", "#14B8A6" })
            {
                var p = DonutLook.Resolve(style.Id, accent);
                double hover = DonutLook.Luma(DonutLook.Mix(DonutLook.C(p.Hover1), DonutLook.C(p.Hover2), .5));
                double label = DonutLook.Luma(((SolidColorBrush)DonutLook.HoverLabel(p)).Color);
                Assert.True(Math.Abs(hover - label) > .38, $"{style.Id} {accent}: {hover:0.00} / {label:0.00}");
            }
    }

    /// <summary>Lays out both kinds of ring in every style and shape; needs the running Application of the hub test.</summary>
    internal static void DrawEveryStyle()
    {
        var s = SettingsService.Current;
        var before = (s.DonutStyle, s.DonutShape);
        try
        {
            foreach (var style in DonutLook.Styles)
                foreach (var (shape, _) in DonutLook.Shapes)
                {
                    (s.DonutStyle, s.DonutShape) = (style.Id, shape);
                    var menu = new DonutMenuWindow(new ConverterService());
                    foreach (var files in new[] { null, new[] { "clip.mp4" } })
                    {
                        var layer = menu.Render(files, null, .5, hover: 1);
                        layer.Measure(new Size(360, 406)); layer.Arrange(new Rect(0, 0, 360, 406));
                        var slices = (Canvas)menu.FindName("SliceLayer");
                        Assert.InRange(slices.Children.Count, 3, 8);
                    }
                    menu.Close();
                }
        }
        finally { (s.DonutStyle, s.DonutShape) = before; }
    }

    /// <summary>Saves pictures of every style, the settings cards and the transfer window (NEGAR_RENDER_DIR=folder).</summary>
    [Fact]
    public void RenderStyles()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("NEGAR_RENDER_DIR"))) return;
        DesktopThemeAndClockTests.RunSta(RenderAll);
    }

    private static void RenderAll()
    {
        string temp = Directory.CreateTempSubdirectory().FullName, original = AppPaths.DataDir;
        string? output = Environment.GetEnvironmentVariable("NEGAR_RENDER_DIR");
        AppPaths.DataDir = temp;
        var application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var s = SettingsService.Current;
        var before = (s.DonutStyle, s.DonutShape);
        try
        {
            application.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/Shamsa;component/Themes/Dark.xaml", UriKind.Relative) });
            ThemeService.Apply(s);
            void Pump(int ms)
            {
                var frame = new System.Windows.Threading.DispatcherFrame();
                var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
                timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
                timer.Start();
                System.Windows.Threading.Dispatcher.PushFrame(frame);
            }
            void Save(FrameworkElement root, double w, double h, string name)
            {
                root.Measure(new Size(w, h)); root.Arrange(new Rect(0, 0, w, h)); root.UpdateLayout();
                if (output == null) return;
                Pump(1200);
                var bitmap = new RenderTargetBitmap((int)w, (int)h, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(root);
                var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bitmap));
                using var fs = File.Create(Path.Combine(output, name + ".png")); png.Save(fs);
            }
            // a colourful "screen" behind the glass
            var px = new byte[120 * 120 * 4];
            for (int y = 0; y < 120; y++) for (int x = 0; x < 120; x++)
            {
                int i = (y * 120 + x) * 4; bool stripe = (x / 20 + y / 20) % 2 == 0;
                px[i] = (byte)(stripe ? 220 : 40); px[i + 1] = (byte)(x * 2); px[i + 2] = (byte)(255 - y * 2); px[i + 3] = 255;
            }
            var sharp = BitmapSource.Create(120, 120, 96, 96, PixelFormats.Bgr32, null, (byte[])px.Clone(), 480);
            var blurred = DonutLook.Blur(px, 120, 120);
            var wall = new WrapPanel { FlowDirection = FlowDirection.RightToLeft, Background = new ImageBrush(sharp) { TileMode = TileMode.Tile, Viewport = new Rect(0, 0, 400, 410), ViewportUnits = BrushMappingMode.Absolute } };
            string file = Path.Combine(temp, "clip.mp4");
            File.WriteAllText(file, "x");
            int k = 0;
            foreach (var style in DonutLook.Styles)
            {
                s.DonutStyle = style.Id;
                s.DonutShape = DonutLook.Shapes[k % DonutLook.Shapes.Length].Id;
                var menu = new DonutMenuWindow(new ConverterService());
                var layer = menu.Render(k % 2 == 0 ? null : new[] { file }, blurred, DonutLook.Brightness(blurred), hover: 1);
                UiHost.Detach(layer);
                System.Windows.Documents.TextElement.SetFontFamily(layer, (FontFamily)application.FindResource("UiFont"));
                wall.Children.Add(new Border { Width = 400, Height = 410, Child = layer });
                k++;
            }
            Save(wall, 1200, 1230, "donut-styles");

            foreach (var (name, build) in new (string, Func<FrameworkElement>)[] { ("donut-look", () => DonutSettingsCards.Look(() => { })), ("donut-apps", DonutSettingsCards.Apps), ("donut-programs", DonutSettingsCards.Programs), ("backup-card", SettingsTransfer.Card) })
            {
                var page = new Border { Child = build(), Padding = new Thickness(16), FlowDirection = FlowDirection.RightToLeft };
                page.SetResourceReference(Border.BackgroundProperty, "BgBrush");
                page.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "TextBrush");
                page.SetResourceReference(System.Windows.Documents.TextElement.FontFamilyProperty, "UiFont");
                Save(new Grid { Children = { page } }, 980, name switch { "donut-look" => 1180, "donut-programs" => 760, "backup-card" => 260, _ => 620 }, name);
            }

            var d = new DesktopSettings();
            var widgets = new WrapPanel { FlowDirection = FlowDirection.RightToLeft, Background = new ImageBrush(sharp) };
            k = 0;
            foreach (var (surface, _) in WidgetGlass.Surfaces)
            {
                d.Widgets.Shape = WidgetGlass.Shapes[k++ % WidgetGlass.Shapes.Length].Id;
                d.Widgets.Effect = WidgetGlass.Effects[k % WidgetGlass.Effects.Length].Id;
                var p = new WidgetPlacement { Kind = k % 2 == 0 ? "clock" : "progress", Surface = surface };
                var frame = WidgetWindow.Frame(WidgetViews.Build(p, d), p, d, new Rect(100, 100, 280, 170));
                frame.Width = 280; frame.Height = 170; frame.Margin = new Thickness(10);
                System.Windows.Documents.TextElement.SetFontFamily(frame, DesktopTheme.Font);
                widgets.Children.Add(frame);
            }
            Save(widgets, 1200, 580, "widget-surfaces");

            var programMenu = new DonutMenuWindow(new ConverterService());
            var programLayer = programMenu.Render(null, blurred, DonutLook.Brightness(blurred), hover: 2, ring: ProgramRings.Defaults()[0]);
            UiHost.Detach(programLayer);
            System.Windows.Documents.TextElement.SetFontFamily(programLayer, (FontFamily)application.FindResource("UiFont"));
            Save(new Grid { Background = Brushes.DimGray, Children = { programLayer } }, 400, 410, "donut-photoshop");

            if (output == null) return;
            if (Environment.GetEnvironmentVariable("NEGAR_FFMPEG") is { Length: > 0 } ffmpeg)
            {
                string photo = Path.Combine(temp, "photo.jpg");
                Assert.True(ConverterService.RunFfmpegAsync(ffmpeg, new List<string> { "-nostdin", "-y", "-f", "lavfi", "-i", "mandelbrot=s=1600x1000", "-frames:v", "1", "-update", "1", "-q:v", "1", photo }, null, default).GetAwaiter().GetResult().Ok);
                var compare = new QualityCompareWindow(new[] { photo, photo }, 0, new CompressionSettings { QualityPercent = 15, Preset = 4 }, _ => { });
                // as in the running app: what follows an await comes back to the window's thread
                System.Threading.SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext());
                var loading = compare.LoadAsync();
                for (int i = 0; i < 60 && !loading.IsCompleted; i++) Pump(250);
                Assert.True(loading.IsCompletedSuccessfully, loading.Exception?.ToString());
                var content = UiHost.TakeContent(compare)!;
                content.FlowDirection = FlowDirection.RightToLeft;
                System.Windows.Documents.TextElement.SetFontFamily(content, (FontFamily)application.FindResource("UiFont"));
                Save(new Grid { Background = ToolUi.Bg, Children = { content } }, 1080, 760, "compare");
                compare.Close();
            }

            // The transfer window, built but never shown: no service is started.
            TransferSettings.Reload();
            TransferSettings.Trust(new string('c', 64), "گوشی من");
            string arrived = Path.Combine(temp, "IMG_2041 سفر.png");
            using (var fs = File.Create(arrived)) { var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(sharp)); png.Save(fs); }
            ReceiveHistory.Add(new TransferSession { Incoming = true, PeerAlias = "گوشی من", Items = new[] { ("IMG_2041 سفر.png", 3L << 20), ("clip.mp4", 90L << 20), ("پاک‌شده.pdf", 400_000L) }
                .Select(f => new TransferItem { Id = f.Item1, Name = f.Item1, Size = f.Item2, Path = Path.Combine(temp, f.Item1), State = TransferState.Done }).ToList() });
            var phone = (Window)Activator.CreateInstance(typeof(PhoneWindow), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance, null, new object[] { new[] { file } }, null)!;
            var body = UiHost.TakeContent(phone)!;
            body.FlowDirection = FlowDirection.RightToLeft;
            System.Windows.Documents.TextElement.SetFontFamily(body, (FontFamily)application.FindResource("UiFont"));
            System.Windows.Documents.TextElement.SetForeground(body, Brushes.White);
            var host = new Grid { Children = { body } };
            for (int page = 0; page < 3; page++)
            {
                typeof(PhoneWindow).GetMethod("Go", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(phone, new object[] { page });
                Save(host, 1000, 690, "phone-" + page);
            }
            var question = new IncomingRequest("Galaxy S24", "Samsung", "mobile", System.Net.IPAddress.Parse("192.168.1.20"),
                new[] { new FileDto { Id = "1", FileName = "IMG_0012.jpg", Size = 3 << 20 }, new FileDto { Id = "2", FileName = "سفر.mp4", Size = 90 << 20 } }, false) { Verified = new string('b', 64) };
            _ = typeof(PhoneWindow).GetMethod("AskAsync", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(phone, new object[] { question, default(System.Threading.CancellationToken) });
            Save(host, 1000, 690, "phone-ask");
            phone.Close();
        }
        finally
        {
            (s.DonutStyle, s.DonutShape) = before;
            application.Shutdown();
            AppPaths.DataDir = original;
            TransferSettings.Reload();
            Directory.Delete(temp, true);
        }
    }

    /// <summary>Opens the real ring for two seconds (NEGAR_LIVE_MENU=1): glass, animations, paging and closing.</summary>
    [Fact]
    public void LiveRingOpensPagesAndCloses()
    {
        if (Environment.GetEnvironmentVariable("NEGAR_LIVE_MENU") != "1") return;
        DesktopThemeAndClockTests.RunSta(() =>
        {
            string temp = Directory.CreateTempSubdirectory().FullName, original = AppPaths.DataDir;
            AppPaths.DataDir = temp;
            var application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            var s = SettingsService.Current;
            try
            {
                application.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/Shamsa;component/Themes/Dark.xaml", UriKind.Relative) });
                ThemeService.Apply(s);
                s.DonutStyle = "frost"; s.DonutShape = "wedge"; s.DonutOpening = "bloom"; s.DonutSizePercent = 120; s.QuickApps = Many(10);
                void Pump(int ms)
                {
                    var frame = new System.Windows.Threading.DispatcherFrame();
                    var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
                    timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
                    timer.Start();
                    System.Windows.Threading.Dispatcher.PushFrame(frame);
                }
                var menu = new DonutMenuWindow(new ConverterService());
                T Part<T>(string name) where T : class => (T)menu.FindName(name);
                menu.OpenLauncher(new Point(900, 500));
                Assert.True(menu.IsVisible && menu.IsLauncherMode);
                Assert.NotNull(Part<System.Windows.Shapes.Ellipse>("FrostRing").Fill);
                Assert.Equal(432, menu.Width, 1);
                Pump(600);
                if (menu.IsVisible) // closes by itself when another window takes the focus
                {
                    var titles = new List<string>();
                    for (int i = 0; i < 4; i++) { menu.FlipFace(); Pump(320); titles.Add(Part<TextBlock>("CenterTitle").Text); }
                    Assert.Equal(new[] { "برنامه‌ها", "ابزارها", "پوشه‌ها", "برنامه‌ها" }, titles);
                }
                menu.HideMenu();
                menu.OpenLauncher(new Point(900, 500), default, ProgramRings.Defaults()[0]);
                Pump(600);
                if (menu.IsVisible)
                {
                    var titles = new List<string> { Part<TextBlock>("CenterTitle").Text };
                    for (int i = 0; i < 5; i++) { menu.FlipFace(); Pump(320); titles.Add(Part<TextBlock>("CenterTitle").Text); }
                    Assert.Equal(new[] { "فتوشاپ", "برنامه‌ها", "برنامه‌ها", "ابزارها", "پوشه‌ها", "فتوشاپ" }, titles);
                }
                menu.HideMenu();
                Assert.False(menu.IsVisible || menu.IsLauncherMode);
                Assert.Null(Part<System.Windows.Shapes.Ellipse>("FrostRing").Fill);
                menu.Close();
            }
            finally
            {
                (s.DonutStyle, s.DonutShape, s.DonutOpening, s.DonutSizePercent, s.QuickApps) = ("negar", "circle", "pop", 100, null);
                application.Shutdown();
                AppPaths.DataDir = original;
                Directory.Delete(temp, true);
            }
        });
    }

    [Fact]
    public void AWidgetCanHaveItsOwnSurface()
    {
        var s = new DesktopSettings();
        s.Widgets.Surface = "dark";
        Assert.Equal("dark", WidgetGlass.SurfaceOf(new WidgetPlacement(), s));
        Assert.Equal("gold", WidgetGlass.SurfaceOf(new WidgetPlacement { Surface = "gold" }, s));
        Assert.Equal("dark", WidgetGlass.SurfaceOf(new WidgetPlacement { Surface = "gone" }, s));
        s.Widgets.Surface = "gone";
        Assert.Equal("frost", WidgetGlass.SurfaceOf(new WidgetPlacement(), s));
    }
}
