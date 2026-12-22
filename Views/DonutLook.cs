using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using Shamsa.Desktop.Widgets;
using Shamsa.Services;

namespace Shamsa.Views;

/// <summary>Colours of one radial-menu style.</summary>
internal sealed record DonutPalette
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    /// <summary>Real frosted glass: a blurred copy of the screen behind the ring.</summary>
    public bool Frosted { get; init; }
    public bool Gloss { get; init; }
    public bool Light { get; init; }
    /// <summary>Slices keep the colour of their action family (green = compress, amber = audio…).</summary>
    public bool ActionRims { get; init; }
    public required string Back1 { get; init; }
    public required string Back2 { get; init; }
    public required string BackRim { get; init; }
    public required string Slice1 { get; init; }
    public required string Slice2 { get; init; }
    public required string SliceRim { get; init; }
    public required string Hover1 { get; init; }
    public required string Hover2 { get; init; }
    public string HoverRim { get; init; } = "#FFFFE599";
    public required string Center1 { get; init; }
    public required string Center2 { get; init; }
    public required string CenterRim { get; init; }
    public string Label { get; init; } = "#FFFFFFFF";
    public string Title { get; init; } = "#FFF6D379";
    public string Hint { get; init; } = "#FFE2E8F0";
    public string Bar { get; init; } = "#EB101E37";
}

/// <summary>Styles, slice shapes and opening effects of the radial menu, shared by the menu and its settings page.</summary>
internal static class DonutLook
{
    public static readonly DonutPalette[] Styles =
    {
        new() { Id = "negar", Name = "نگارخانه", ActionRims = true, Back1 = "#ED142649", Back2 = "#A7173254", BackRim = "#BDDAF6FF", Slice1 = "#CE405C80", Slice2 = "#AC102341", SliceRim = "#CCE5B85B",
            Hover1 = "#FF3DA4E6", Hover2 = "#FF1256A7", Center1 = "#FF2F7FC4", Center2 = "#EE124169", CenterRim = "#FFE5B85B" },
        new() { Id = "frost", Name = "شیشهٔ مات", Frosted = true, Gloss = true, Back1 = "#66101A2E", Back2 = "#8C101A2E", BackRim = "#B0FFFFFF", Slice1 = "#4DFFFFFF", Slice2 = "#1FFFFFFF", SliceRim = "#99FFFFFF",
            Hover1 = "#F03DA4E6", Hover2 = "#F01256A7", HoverRim = "#FFFFFFFF", Center1 = "#59FFFFFF", Center2 = "#2EFFFFFF", CenterRim = "#D0FFFFFF", Title = "#FFFFFFFF", Bar = "#D9152238" },
        new() { Id = "clear", Name = "شیشهٔ شفاف", Gloss = true, Back1 = "#5C0E1626", Back2 = "#380E1626", BackRim = "#8CFFFFFF", Slice1 = "#B3283A56", Slice2 = "#B3101A2C", SliceRim = "#80FFFFFF",
            Hover1 = "#F02DD4BF", Hover2 = "#F00F766E", HoverRim = "#FFFFFFFF", Center1 = "#CC22334E", Center2 = "#CC0E1626", CenterRim = "#B0FFFFFF", Title = "#FFFFFFFF", Bar = "#CC0E1626" },
        new() { Id = "light", Name = "شیشهٔ روشن", Frosted = true, Light = true, Gloss = true, Back1 = "#B8F4F8FF", Back2 = "#9CDCE8F7", BackRim = "#FFFFFFFF", Slice1 = "#F2FFFFFF", Slice2 = "#CCE8F0FB", SliceRim = "#FFFFFFFF",
            Hover1 = "#FFBFE3FF", Hover2 = "#FF8CC8FA", HoverRim = "#FF2F7FC4", Center1 = "#F7FFFFFF", Center2 = "#E0DDE9F8", CenterRim = "#FF7FB4E6",
            Label = "#FF0F1D33", Title = "#FF12487A", Hint = "#FF33475F", Bar = "#F2F4F8FF" },
        new() { Id = "dark", Name = "شیشهٔ تیره", Frosted = true, Back1 = "#C7060A14", Back2 = "#B8060A14", BackRim = "#59FFFFFF", Slice1 = "#E6222B3B", Slice2 = "#E60D121C", SliceRim = "#40FFFFFF",
            Hover1 = "#FFE2E8F0", Hover2 = "#FF94A3B8", HoverRim = "#FFFFFFFF", Center1 = "#F01B2433", Center2 = "#F0090D16", CenterRim = "#73FFFFFF", Title = "#FFFFFFFF", Bar = "#F0090D16" },
        new() { Id = "liquid", Name = "شیشهٔ مایع", Frosted = true, Gloss = true, Back1 = "#85204E8C", Back2 = "#A6431F78", BackRim = "#E6BDF4FF", Slice1 = "#8C38BDF8", Slice2 = "#8C7C3AED", SliceRim = "#CCE0F7FF",
            Hover1 = "#FFF472B6", Hover2 = "#FF7C3AED", HoverRim = "#FFFFFFFF", Center1 = "#D92A6FC9", Center2 = "#D94C1D95", CenterRim = "#FFBDF4FF", Title = "#FFFFFFFF", Bar = "#E6201B4F" },
        new() { Id = "neon", Name = "نئون", Back1 = "#F2070812", Back2 = "#E00A0B1E", BackRim = "#FF22D3EE", Slice1 = "#FF12142B", Slice2 = "#FF090A17", SliceRim = "#FFE879F9",
            Hover1 = "#FFA21CAF", Hover2 = "#FF0E7490", HoverRim = "#FF67E8F9", Center1 = "#FF14162F", Center2 = "#FF070812", CenterRim = "#FF22D3EE", Title = "#FF67E8F9", Bar = "#F2070812" },
        new() { Id = "gold", Name = "لاجورد و طلا", Back1 = "#F2132A63", Back2 = "#F20A1740", BackRim = "#FFE5B85B", Slice1 = "#FF1D3F8F", Slice2 = "#FF0D1F52", SliceRim = "#FFE5B85B",
            Hover1 = "#FFB8862B", Hover2 = "#FF7A5312", HoverRim = "#FFFFF1C2", Center1 = "#FF214AA5", Center2 = "#FF0B1A48", CenterRim = "#FFF6D379", Bar = "#F20A1740" },
        new() { Id = "theme", Name = "هماهنگ با تم", Gloss = true, Back1 = "#E6101A2C", Back2 = "#CC0B1322", BackRim = "#66FFFFFF", Slice1 = "#F01E2B42", Slice2 = "#F0111A2B", SliceRim = "#59FFFFFF",
            Hover1 = "#FF14B8A6", Hover2 = "#FF0F766E", Center1 = "#FF1E2B42", Center2 = "#FF0F1828", CenterRim = "#FF14B8A6", Title = "#FFFFFFFF", Bar = "#F0101A2C" },
    };

    public static readonly (string Id, string Name)[] Shapes =
        { ("circle", "دایره"), ("squircle", "گوشه‌گرد"), ("hexagon", "شش‌ضلعی"), ("shamsa", "شمسه"), ("leaf", "گلبرگ"), ("wedge", "قاچ حلقه") };

    public static readonly (string Id, string Name)[] Openings =
        { ("pop", "پرش نرم"), ("bloom", "شکفتن"), ("spin", "چرخش"), ("zoom", "بزرگ‌نمایی"), ("fade", "محو") };

    public static DonutPalette Style(string? id) => Styles.FirstOrDefault(s => s.Id == id) ?? Styles[0];
    public static string Shape(string? id) => Shapes.Any(s => s.Id == id) ? id! : "circle";
    public static string Opening(string? id) => Openings.Any(s => s.Id == id) ? id! : "pop";

    // ------------------------------------------------------------------ brushes

    public static Color C(string hex) => (Color)ColorConverter.ConvertFromString(hex);

    public static Brush Solid(string hex) => ToolUi.Frozen(hex);

    public static Brush Gradient(string top, string bottom, bool gloss = false) => Gradient(C(top), C(bottom), gloss);

    public static Brush Gradient(Color top, Color bottom, bool gloss = false)
    {
        var g = new LinearGradientBrush { StartPoint = new Point(.25, 0), EndPoint = new Point(.75, 1) };
        if (gloss)
        {
            g.GradientStops.Add(new GradientStop(Mix(top, Color.FromArgb(255, 255, 255, 255), .38), 0));
            g.GradientStops.Add(new GradientStop(top, .38));
        }
        else g.GradientStops.Add(new GradientStop(top, 0));
        g.GradientStops.Add(new GradientStop(bottom, 1));
        g.Freeze();
        return g;
    }

    public static Color Mix(Color a, Color b, double t) => Color.FromArgb((byte)(a.A + (b.A - a.A) * t), (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

    /// <summary>The palette with the user's own accent colour (or the app's accent for the "theme" style) worked in.</summary>
    public static DonutPalette Resolve(string? styleId, string? accentHex)
    {
        var p = Style(styleId);
        Color accent;
        if (ThemeService.TryParseAccent(accentHex, out var own)) accent = own;
        else if (p.Id == "theme" && Application.Current?.TryFindResource("AccentBrush") is SolidColorBrush b) accent = b.Color;
        else return p;
        accent.A = 255;
        string Hex(Color c) => c.ToString();
        var label = C(p.Label);
        // The label must stay readable on the hovered slice, whatever colour was picked.
        var hover = p.Light ? Mix(accent, Colors.White, .55) : Luma(accent) > .62 ? Mix(accent, Colors.Black, .35) : accent;
        _ = label;
        return p with { Hover1 = Hex(hover), Hover2 = Hex(Mix(hover, p.Light ? Colors.White : Colors.Black, p.Light ? .2 : .4)), CenterRim = Hex(accent), BackRim = Hex(Mix(accent, C(p.BackRim), .4)) };
    }

    public static double Luma(Color c) => (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) / 255;

    /// <summary>Label colour on a hovered slice ("dark" hovers in silver).</summary>
    public static Brush HoverLabel(DonutPalette p) => Luma(Mix(C(p.Hover1), C(p.Hover2), .5)) > .55 ? Solid("#FF0F1D33") : Brushes.White;

    // ------------------------------------------------------------------ geometry

    public static Geometry Geometry(string shape, double size)
    {
        double c = size / 2;
        Geometry g;
        switch (shape)
        {
            case "squircle": g = new RectangleGeometry(new Rect(1, 1, size - 2, size - 2), size * .3, size * .3); break;
            case "hexagon": g = Polygon(6, i => (c * 1.06, 30 + i * 60), c); break;
            case "shamsa": g = Polygon(16, i => (i % 2 == 0 ? c * 1.12 : c * .94, i * 22.5), c); break;
            case "leaf":
                {
                    double big = size * .5, small = size * .12;
                    var s = new StreamGeometry();
                    using (var x = s.Open())
                    {
                        x.BeginFigure(new Point(big, 1), true, true);
                        x.LineTo(new Point(size - small, 1), true, true);
                        x.ArcTo(new Point(size - 1, small), new Size(small, small), 0, false, SweepDirection.Clockwise, true, true);
                        x.LineTo(new Point(size - 1, size - big), true, true);
                        x.ArcTo(new Point(size - big, size - 1), new Size(big, big), 0, false, SweepDirection.Clockwise, true, true);
                        x.LineTo(new Point(small, size - 1), true, true);
                        x.ArcTo(new Point(1, size - small), new Size(small, small), 0, false, SweepDirection.Clockwise, true, true);
                        x.LineTo(new Point(1, big), true, true);
                        x.ArcTo(new Point(big, 1), new Size(big, big), 0, false, SweepDirection.Clockwise, true, true);
                    }
                    g = s;
                    break;
                }
            default: g = new EllipseGeometry(new Point(c, c), c - 1, c - 1); break;
        }
        g.Freeze();
        return g;
    }

    private static StreamGeometry Polygon(int n, Func<int, (double R, double Degrees)> at, double c)
    {
        Point P(int i) { var (r, d) = at(i); double a = d * Math.PI / 180; return new Point(c + r * Math.Cos(a), c + r * Math.Sin(a)); }
        var g = new StreamGeometry();
        using var x = g.Open();
        x.BeginFigure(P(0), true, true);
        for (int i = 1; i < n; i++) x.LineTo(P(i), true, true);
        return g;
    }

    /// <summary>Slice <paramref name="i"/> of <paramref name="n"/> as a piece of the ring itself, with an even gap to its neighbours.</summary>
    public static Geometry Wedge(int i, int n, double center, double inner, double outer, double gap = 7)
    {
        double from = (-90 + (i - .5) * 360.0 / n) * Math.PI / 180, to = (-90 + (i + .5) * 360.0 / n) * Math.PI / 180;
        Point P(double r, double a) => new(center + r * Math.Cos(a), center + r * Math.Sin(a));
        double go = gap / 2 / outer, gi = gap / 2 / inner;
        bool large = to - from > Math.PI;
        var g = new StreamGeometry();
        using (var x = g.Open())
        {
            x.BeginFigure(P(inner, from + gi), true, true);
            x.LineTo(P(outer, from + go), true, true);
            x.ArcTo(P(outer, to - go), new Size(outer, outer), 0, large, SweepDirection.Clockwise, true, true);
            x.LineTo(P(inner, to - gi), true, true);
            x.ArcTo(P(inner, from + gi), new Size(inner, inner), 0, large, SweepDirection.Counterclockwise, true, true);
        }
        g.Freeze();
        return g;
    }

    // ------------------------------------------------------------------ frosted glass

    /// <summary>
    /// A small blurred copy of the screen area (physical pixels) the ring is about to cover. Taken once when the menu
    /// opens, kept in memory only while it is shown. Null when the screen cannot be read.
    /// </summary>
    public static BitmapSource? Frost(int x, int y, int width, int height)
    {
        if (width < 8 || height < 8) return null;
        try
        {
            const int size = 120;
            using var full = new System.Drawing.Bitmap(width, height, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
            using (var g = System.Drawing.Graphics.FromImage(full)) g.CopyFromScreen(x, y, 0, 0, full.Size);
            using var small = new System.Drawing.Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
            using (var g = System.Drawing.Graphics.FromImage(small))
            {
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBilinear;
                g.DrawImage(full, 0, 0, size, size);
            }
            var data = small.LockBits(new System.Drawing.Rectangle(0, 0, size, size), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
            var pixels = new byte[size * size * 4];
            try { System.Runtime.InteropServices.Marshal.Copy(data.Scan0, pixels, 0, pixels.Length); }
            finally { small.UnlockBits(data); }
            return Blur(pixels, size, size);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or ArgumentException or InvalidOperationException or System.Runtime.InteropServices.ExternalException)
        {
            AppLog.Warn("Menu glass: " + ex.Message);
            return null;
        }
    }

    internal static BitmapSource Blur(byte[] pixels, int w, int h)
    {
        for (int pass = 0; pass < 3; pass++) { WidgetGlass.BoxBlur(pixels, w, h, 4, true); WidgetGlass.BoxBlur(pixels, w, h, 4, false); }
        var result = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr32, null, pixels, w * 4);
        result.Freeze();
        return result;
    }

    /// <summary>0 (black) .. 1 (white): how bright the picture behind the glass is.</summary>
    public static double Brightness(BitmapSource image)
    {
        var px = new byte[image.PixelWidth * image.PixelHeight * 4];
        image.CopyPixels(px, image.PixelWidth * 4, 0);
        double sum = 0;
        for (int i = 0; i < px.Length; i += 4) sum += 0.114 * px[i] + 0.587 * px[i + 1] + 0.299 * px[i + 2];
        return sum / (px.Length / 4) / 255;
    }

    // ------------------------------------------------------------------ preview for the settings page

    public static FrameworkElement Preview(string style, string shape, string? accent, double width = 132)
    {
        var p = Resolve(style, accent);
        var canvas = new Canvas { Width = 360, Height = 360, FlowDirection = FlowDirection.LeftToRight, IsHitTestVisible = false };
        // Something colourful behind it, so the difference between clear, frosted and solid is visible.
        canvas.Children.Add(new System.Windows.Shapes.Rectangle { Width = 360, Height = 360, RadiusX = 46, RadiusY = 46, Fill = Gradient("#FF2B6CB0", "#FF0F766E") });
        void Dot(double x, double y, double d, string hex)
        {
            var e = new System.Windows.Shapes.Ellipse { Width = d, Height = d, Fill = Solid(hex) };
            if (p.Frosted) e.Effect = new BlurEffect { Radius = 34 };
            Canvas.SetLeft(e, x); Canvas.SetTop(e, y); canvas.Children.Add(e);
        }
        Dot(28, 40, 110, "#FFF59E0B"); Dot(210, 190, 120, "#FFEC4899"); Dot(220, 40, 70, "#FFFDE68A");
        var back = new System.Windows.Shapes.Ellipse { Width = 328, Height = 328, Fill = Gradient(p.Back1, p.Back2), Stroke = Solid(p.BackRim), StrokeThickness = 3 };
        Canvas.SetLeft(back, 16); Canvas.SetTop(back, 16); canvas.Children.Add(back);
        for (int i = 0; i < 6; i++)
        {
            var path = new System.Windows.Shapes.Path { Fill = i == 1 ? Gradient(p.Hover1, p.Hover2) : Gradient(p.Slice1, p.Slice2, p.Gloss), Stroke = Solid(i == 1 ? p.HoverRim : p.SliceRim), StrokeThickness = 3, StrokeLineJoin = PenLineJoin.Round };
            if (shape == "wedge") path.Data = Wedge(i, 6, 180, 68, 158);
            else
            {
                double a = (-90 + i * 60) * Math.PI / 180;
                path.Data = Geometry(shape, 84);
                Canvas.SetLeft(path, 180 + 112 * Math.Cos(a) - 42); Canvas.SetTop(path, 180 + 112 * Math.Sin(a) - 42);
            }
            canvas.Children.Add(path);
        }
        var hub = new System.Windows.Shapes.Ellipse { Width = 104, Height = 104, Fill = Gradient(p.Center1, p.Center2), Stroke = Solid(p.CenterRim), StrokeThickness = 4 };
        Canvas.SetLeft(hub, 128); Canvas.SetTop(hub, 128); canvas.Children.Add(hub);
        return new Viewbox { Child = canvas, Width = width, Height = width };
    }
}
