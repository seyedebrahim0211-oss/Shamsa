using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using Shamsa.Desktop.Personalize;
using Shamsa.Services;

namespace Shamsa.Desktop.Widgets;

/// <summary>
/// The look of a widget's card. Frosted glass is drawn from a tiny blurred copy of the wallpaper cut out behind the
/// widget: it looks like real glass and costs nothing while idle (no live blur, no extra GPU work).
/// </summary>
internal static class WidgetGlass
{
    public static readonly (string Id, string Name)[] Surfaces =
    {
        ("frost", "شیشهٔ مات"), ("tinted", "شیشهٔ رنگی"), ("clear", "شیشهٔ شفاف"), ("liquid", "شیشهٔ مایع"),
        ("dark", "شیشهٔ تیره"), ("aurora", "شفق"), ("neon", "نئون"), ("gold", "لاجورد و طلا"), ("theme", "هماهنگ با تم"), ("flat", "تخت"),
    };

    public static readonly (string Id, string Name)[] Shapes =
        { ("theme", "مثل تم"), ("sharp", "تیز"), ("round", "خیلی گرد"), ("leaf", "گلبرگ"), ("ticket", "برگه") };

    public static readonly (string Id, string Name)[] Effects =
        { ("shine", "برق شیشه"), ("glow", "درخشش لبه"), ("lift", "بالا آمدن"), ("none", "بدون جلوه") };

    public static readonly (string Id, string Name)[] Openings =
        { ("fade", "محو"), ("rise", "بالا آمدن"), ("pop", "پرش نرم"), ("none", "بدون حرکت") };

    public static bool UsesWallpaper(string surface) => surface is "frost" or "tinted";

    private static bool Known(string? id) => Surfaces.Any(x => x.Id == id);

    /// <summary>The widget's own surface, or the common one.</summary>
    public static string SurfaceOf(WidgetPlacement p, DesktopSettings s) => Known(p.Surface) ? p.Surface! : Known(s.Widgets.Surface) ? s.Widgets.Surface : "frost";

    internal static CornerRadius Corners(string? shape, double theme) => shape switch
    {
        "sharp" => new CornerRadius(3),
        "round" => new CornerRadius(30),
        "leaf" => new CornerRadius(36, 8, 36, 8),
        "ticket" => new CornerRadius(30, 30, 6, 6),
        _ => new CornerRadius(Math.Max(10, theme)),
    };

    // ------------------------------------------------------------------ blurred wallpaper

    private const int BlurWidth = 200;
    private static string? _key;
    private static BitmapSource? _blurred;
    private static byte[] _pixels = [];

    /// <summary>Forgets the cached copy when the wallpaper file changed. Returns true when there is something new to draw.</summary>
    public static bool Refresh()
    {
        string path = PersonalizeStudioPage.SafePreviewMode || WallpaperService.CurrentFit() != WallpaperFit.Fill ? "" : WallpaperService.CurrentWallpaper();
        string key = File.Exists(path) ? path + "|" + File.GetLastWriteTimeUtc(path).Ticks : "";
        if (key == _key) return false;
        _key = key; _blurred = null; _pixels = [];
        if (key.Length == 0) return true;
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad; image.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            image.DecodePixelWidth = BlurWidth; image.UriSource = new Uri(path);
            image.EndInit();
            var source = new FormatConvertedBitmap(image, PixelFormats.Bgr32, null, 0);
            int w = source.PixelWidth, h = source.PixelHeight;
            var pixels = new byte[w * h * 4];
            source.CopyPixels(pixels, w * 4, 0);
            for (int pass = 0; pass < 3; pass++) { BoxBlur(pixels, w, h, 4, true); BoxBlur(pixels, w, h, 4, false); }
            var result = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr32, null, pixels, w * 4);
            result.Freeze();
            _pixels = pixels; _blurred = result;
        }
        catch (Exception ex) { AppLog.Warn("Widget glass: " + ex.Message); }
        return true;
    }

    internal static void BoxBlur(byte[] px, int w, int h, int radius, bool horizontal)
    {
        int length = horizontal ? w : h, lines = horizontal ? h : w, step = horizontal ? 4 : w * 4, next = horizontal ? w * 4 : 4;
        var line = new byte[length];
        for (int l = 0; l < lines; l++)
            for (int c = 0; c < 3; c++)
            {
                int start = l * next + c, sum = 0, window = radius * 2 + 1;
                for (int i = 0; i < length; i++) line[i] = px[start + i * step];
                for (int i = -radius; i <= radius; i++) sum += line[Math.Clamp(i, 0, length - 1)];
                for (int i = 0; i < length; i++)
                {
                    px[start + i * step] = (byte)(sum / window);
                    sum += line[Math.Min(length - 1, i + radius + 1)] - line[Math.Max(0, i - radius)];
                }
            }
    }

    /// <summary>The part of a "Fill" wallpaper (relative 0..1) that lies behind <paramref name="widget"/> on <paramref name="monitor"/>.</summary>
    internal static Rect Behind(Rect widget, Rect monitor, double imageWidth, double imageHeight)
    {
        double scale = Math.Max(monitor.Width / imageWidth, monitor.Height / imageHeight);
        double shownWidth = imageWidth * scale, shownHeight = imageHeight * scale;
        return new Rect((widget.X - monitor.X + (shownWidth - monitor.Width) / 2) / shownWidth,
                        (widget.Y - monitor.Y + (shownHeight - monitor.Height) / 2) / shownHeight,
                        widget.Width / shownWidth, widget.Height / shownHeight);
    }

    private static double Brightness(Rect part)
    {
        if (_blurred is not { } image) return 0.5;
        int w = image.PixelWidth, h = image.PixelHeight;
        int x0 = Math.Clamp((int)(part.Left * w), 0, w - 1), x1 = Math.Clamp((int)(part.Right * w), x0, w - 1);
        int y0 = Math.Clamp((int)(part.Top * h), 0, h - 1), y1 = Math.Clamp((int)(part.Bottom * h), y0, h - 1);
        double sum = 0; int n = 0;
        for (int y = y0; y <= y1; y++)
            for (int x = x0; x <= x1; x++, n++)
            {
                int i = (y * w + x) * 4;
                sum += (0.114 * _pixels[i] + 0.587 * _pixels[i + 1] + 0.299 * _pixels[i + 2]) / 255;
            }
        return sum / n;
    }

    // ------------------------------------------------------------------ frame

    private static LinearGradientBrush Gradient(double angle, params (Color Color, double At)[] stops)
    {
        var brush = new LinearGradientBrush(new GradientStopCollection(stops.Select(s => new GradientStop(s.Color, s.At))), angle);
        brush.Freeze();
        return brush;
    }

    private static Color Alpha(Color c, double alpha) => Color.FromArgb((byte)Math.Clamp(alpha, 0, 255), c.R, c.G, c.B);

    /// <summary>Glass card around <paramref name="content"/>. <paramref name="bounds"/> (screen DIPs) enables real frosting.</summary>
    public static Border Frame(FrameworkElement content, WidgetPlacement p, DesktopSettings s, Rect? bounds = null)
    {
        var radius = Corners(s.Widgets.Shape, s.Theme.CornerRadius);
        var layers = new Grid();
        string surface = SurfaceOf(p, s);
        var tint = DesktopTheme.ParseColor(s.Theme.GlassTintHex, Color.FromRgb(0x0B, 0x13, 0x24));
        var accent = DesktopTheme.Accent(s);
        Brush? foreground = null;
        double brightness = 0.5;

        if (UsesWallpaper(surface) && bounds is { } b && string.IsNullOrEmpty(p.ColorHex))
        {
            Refresh();
            var monitor = DesktopDisplay.BoundsDip(s);
            if (_blurred is { } blurred && monitor.Width > 0 && b.Width > 0 && b.Height > 0)
            {
                var part = Behind(b, monitor, blurred.PixelWidth, blurred.PixelHeight);
                brightness = Brightness(part);
                var picture = new ImageBrush(blurred) { ViewboxUnits = BrushMappingMode.RelativeToBoundingBox, Viewbox = part, Stretch = Stretch.Fill };
                picture.Freeze();
                // Left to right, or WPF mirrors the picture inside a right-to-left window.
                layers.Children.Add(new Border { Background = picture, CornerRadius = radius, FlowDirection = FlowDirection.LeftToRight });
            }
        }
        bool frosted = layers.Children.Count > 0;
        // White text must stay readable on a bright picture, so the glass darkens with what is behind it.
        double shade = frosted ? 60 + 130 * brightness : 190;

        Brush fill;
        var paper = DesktopTheme.ParseColor(p.ColorHex, Colors.Transparent);
        if (!string.IsNullOrEmpty(p.ColorHex) && paper != Colors.Transparent)
        {
            paper.A = (byte)(p.Kind == "note" ? 235 : Math.Clamp(s.Theme.GlassOpacity * 2.55, 60, 255));
            fill = new SolidColorBrush(paper);
            if ((0.299 * paper.R + 0.587 * paper.G + 0.114 * paper.B) / 255 > 0.6) foreground = new SolidColorBrush(Color.FromRgb(0x1F, 0x29, 0x37));
        }
        else
            fill = surface switch
            {
                "flat" => new SolidColorBrush(Color.FromRgb(25, 39, 62)),
                "dark" => new SolidColorBrush(Color.FromArgb(202, 8, 17, 34)),
                "liquid" => Gradient(55, (Color.FromArgb(206, 66, 117, 148), 0), (Color.FromArgb(175, 19, 40, 70), .37), (Color.FromArgb(191, 18, 26, 54), .7), (Color.FromArgb(184, 40, 99, 113), 1)),
                "aurora" => Gradient(35, (Color.FromArgb(225, 13, 71, 84), 0), (Color.FromArgb(225, 24, 48, 110), .45), (Color.FromArgb(225, 88, 28, 120), 1)),
                "neon" => Gradient(70, (Color.FromArgb(238, 14, 15, 34), 0), (Color.FromArgb(238, 5, 6, 16), 1)),
                "gold" => Gradient(60, (Color.FromArgb(240, 26, 56, 128), 0), (Color.FromArgb(240, 9, 20, 58), 1)),
                "theme" => DesktopTheme.GlassBrush(s),
                "clear" => Gradient(60, (Color.FromArgb(150, 20, 28, 44), 0), (Color.FromArgb(180, 10, 16, 30), 1)),
                "tinted" => Gradient(60, (Alpha(Mix(tint, accent, .42), shade), 0), (Alpha(Mix(tint, accent, .12), shade), 1)),
                _ => new SolidColorBrush(Alpha(Mix(tint, Color.FromRgb(12, 18, 32), .5), shade)),
            };
        layers.Children.Add(new Border { Background = fill, CornerRadius = radius });

        bool glass = surface is not ("flat" or "theme" or "neon" or "gold") && foreground == null;
        if (glass)
            layers.Children.Add(new Border
            {
                CornerRadius = radius, IsHitTestVisible = false,
                Background = Gradient(70, (Color.FromArgb(46, 255, 255, 255), 0), (Color.FromArgb(10, 255, 255, 255), .32), (Color.FromArgb(0, 255, 255, 255), .6))
            });
        content.Margin = new Thickness(15, 13, 15, 13);
        layers.Children.Add(content);
        if (surface is "neon" or "gold" && string.IsNullOrEmpty(p.ColorHex))
        {
            // Two lines: a bright one on the edge and a soft one inside it.
            var line = surface == "neon" ? accent : Color.FromRgb(0xE5, 0xB8, 0x5B);
            layers.Children.Add(new Border { CornerRadius = radius, IsHitTestVisible = false, BorderThickness = new Thickness(1.6), BorderBrush = new SolidColorBrush(line) });
            layers.Children.Add(new Border { CornerRadius = Inset(radius, 4), IsHitTestVisible = false, Margin = new Thickness(surface == "neon" ? 1.6 : 4.5),
                BorderThickness = new Thickness(surface == "neon" ? 3 : 1), BorderBrush = new SolidColorBrush(Alpha(line, surface == "neon" ? 70 : 120)) });
        }
        else if (s.Theme.ShowBorders)
            layers.Children.Add(new Border
            {
                CornerRadius = radius, IsHitTestVisible = false, BorderThickness = new Thickness(1),
                BorderBrush = glass ? Gradient(60, (Color.FromArgb(150, 255, 255, 255), 0), (Color.FromArgb(34, 255, 255, 255), .45), (Color.FromArgb(80, 255, 255, 255), 1)) : DesktopTheme.BorderBrush(s)
            });
        if (foreground != null) ApplyForeground(content, foreground);
        var root = new Border { Child = layers, Margin = new Thickness(2), CornerRadius = radius, Background = Brushes.Transparent };
        AddEffect(root, layers, s.Widgets.Effect, radius, accent);
        return root;
    }

    private static CornerRadius Inset(CornerRadius r, double by) =>
        new(Math.Max(0, r.TopLeft - by), Math.Max(0, r.TopRight - by), Math.Max(0, r.BottomRight - by), Math.Max(0, r.BottomLeft - by));

    /// <summary>Movement only while the pointer enters or leaves: an idle desktop costs nothing.</summary>
    private static void AddEffect(Border root, Grid layers, string? effect, CornerRadius radius, Color accent)
    {
        if (!SystemParameters.ClientAreaAnimation) return;
        DoubleAnimation To(double value, int ms) => new(value, TimeSpan.FromMilliseconds(ms)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        switch (effect)
        {
            case "shine":
                {
                    var move = new TranslateTransform(-1.6, 0);
                    var light = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, .55), RelativeTransform = move };
                    foreach (var (a, at) in new[] { (0, .32), (62, .5), (0, .68) }) light.GradientStops.Add(new GradientStop(Color.FromArgb((byte)a, 255, 255, 255), at));
                    layers.Children.Add(new Border { CornerRadius = radius, IsHitTestVisible = false, Background = light });
                    root.MouseEnter += (_, _) => move.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(-1.6, 1.6, TimeSpan.FromMilliseconds(950)) { EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } });
                    break;
                }
            case "glow":
                {
                    var edge = new Border { CornerRadius = radius, IsHitTestVisible = false, Opacity = 0, BorderThickness = new Thickness(2), BorderBrush = new SolidColorBrush(accent) };
                    var inner = new Border { CornerRadius = Inset(radius, 2), BorderThickness = new Thickness(4), BorderBrush = new SolidColorBrush(Alpha(accent, 80)) };
                    edge.Child = inner;
                    layers.Children.Add(edge);
                    root.MouseEnter += (_, _) => edge.BeginAnimation(UIElement.OpacityProperty, To(1, 200));
                    root.MouseLeave += (_, _) => edge.BeginAnimation(UIElement.OpacityProperty, To(0, 350));
                    break;
                }
            case "lift":
                {
                    // Rests a little smaller, because a widget cannot grow beyond its own window.
                    var scale = new ScaleTransform(.97, .97);
                    root.RenderTransformOrigin = new Point(.5, .5);
                    root.RenderTransform = scale;
                    void Go(double v) { scale.BeginAnimation(ScaleTransform.ScaleXProperty, To(v, 180)); scale.BeginAnimation(ScaleTransform.ScaleYProperty, To(v, 180)); }
                    root.MouseEnter += (_, _) => Go(1);
                    root.MouseLeave += (_, _) => Go(.97);
                    break;
                }
        }
    }

    /// <summary>Plays the chosen opening animation once on a widget window.</summary>
    public static void Open(Window window, string? opening)
    {
        if (opening == "none" || !SystemParameters.ClientAreaAnimation) return;
        window.Opacity = 0;
        window.Loaded += (_, _) =>
        {
            window.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(260)));
            if (window.Content is not Border { Child: Grid layers }) return;
            var ease = new BackEase { Amplitude = .3, EasingMode = EasingMode.EaseOut };
            var time = TimeSpan.FromMilliseconds(420);
            if (opening == "rise")
            {
                var t = new TranslateTransform();
                layers.RenderTransform = t;
                t.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(40, 0, time) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            }
            else if (opening == "pop")
            {
                var t = new ScaleTransform();
                layers.RenderTransformOrigin = new Point(.5, .5);
                layers.RenderTransform = t;
                t.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(.7, 1, time) { EasingFunction = ease });
                t.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(.7, 1, time) { EasingFunction = ease });
            }
        };
    }

    private static Color Mix(Color a, Color b, double t) =>
        Color.FromRgb((byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

    private static void ApplyForeground(DependencyObject root, Brush fg)
    {
        if (root is TextBlock tb) tb.Foreground = fg;
        if (root is TextBox box) { box.Foreground = fg; box.CaretBrush = fg; }
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>()) ApplyForeground(child, fg);
    }
}
