using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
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
        ("dark", "شیشهٔ تیره"), ("theme", "هماهنگ با تم"), ("flat", "تخت"),
    };

    public static bool UsesWallpaper(string surface) => surface is "frost" or "tinted";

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
        var radius = new CornerRadius(Math.Max(10, s.Theme.CornerRadius));
        var layers = new Grid();
        string surface = Surfaces.Any(x => x.Id == s.Widgets.Surface) ? s.Widgets.Surface : "frost";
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
                "theme" => DesktopTheme.GlassBrush(s),
                "clear" => Gradient(60, (Color.FromArgb(150, 20, 28, 44), 0), (Color.FromArgb(180, 10, 16, 30), 1)),
                "tinted" => Gradient(60, (Alpha(Mix(tint, accent, .42), shade), 0), (Alpha(Mix(tint, accent, .12), shade), 1)),
                _ => new SolidColorBrush(Alpha(Mix(tint, Color.FromRgb(12, 18, 32), .5), shade)),
            };
        layers.Children.Add(new Border { Background = fill, CornerRadius = radius });

        bool glass = surface is not ("flat" or "theme") && foreground == null;
        if (glass)
            layers.Children.Add(new Border
            {
                CornerRadius = radius, IsHitTestVisible = false,
                Background = Gradient(70, (Color.FromArgb(46, 255, 255, 255), 0), (Color.FromArgb(10, 255, 255, 255), .32), (Color.FromArgb(0, 255, 255, 255), .6))
            });
        content.Margin = new Thickness(15, 13, 15, 13);
        layers.Children.Add(content);
        if (s.Theme.ShowBorders)
            layers.Children.Add(new Border
            {
                CornerRadius = radius, IsHitTestVisible = false, BorderThickness = new Thickness(1),
                BorderBrush = glass ? Gradient(60, (Color.FromArgb(150, 255, 255, 255), 0), (Color.FromArgb(34, 255, 255, 255), .45), (Color.FromArgb(80, 255, 255, 255), 1)) : DesktopTheme.BorderBrush(s)
            });
        if (foreground != null) ApplyForeground(content, foreground);
        return new Border { Child = layers, Margin = new Thickness(2), CornerRadius = radius, Background = Brushes.Transparent };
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
