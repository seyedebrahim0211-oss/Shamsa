using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Shamsa.Services;

namespace Shamsa.Views;

/// <summary>Small code-only UI kit shared by the media tool windows (FFmpeg setup, trim, compression choices).</summary>
internal static class ToolUi
{
    public static readonly Brush Bg = Frozen("#FF0B1426");
    public static readonly Brush Surface = Frozen("#FF13213D");
    public static readonly Brush SurfaceHi = Frozen("#FF1B2D52");
    public static readonly Brush Border = Frozen("#FF2A3F66");
    public static readonly Brush Text = Frozen("#FFF1F5F9");
    public static readonly Brush Muted = Frozen("#FF94A3B8");
    public static readonly Brush Accent = Frozen("#FF14B8A6");
    public static readonly Brush AccentHi = Frozen("#FF2DD4BF");
    public static readonly Brush Gold = Frozen("#FFE5B85B");
    public static readonly Brush Danger = Frozen("#FFF43F5E");
    public static readonly Brush Success = Frozen("#FF10B981");

    public static Brush Frozen(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }

    /// <summary>Applies the shared dark look: RTL, Vazirmatn, dark caption bar.</summary>
    public static void Style(Window w)
    {
        w.Background = Bg;
        w.Foreground = Text;
        w.FlowDirection = FlowDirection.RightToLeft;
        if (Application.Current?.TryFindResource("UiFont") is FontFamily font) w.FontFamily = font;
        w.FontSize = 13;
        TextOptions.SetTextFormattingMode(w, TextFormattingMode.Display);
        w.SourceInitialized += (_, _) => NativeMethods.TryDarkTitleBar(new WindowInteropHelper(w).Handle);
    }

    public static Button Button(string text, bool primary = false, RoutedEventHandler? onClick = null)
    {
        var b = new Button
        {
            Content = text,
            Padding = new Thickness(18, 8, 18, 8),
            Margin = new Thickness(6, 0, 0, 0),
            MinWidth = 96,
            Cursor = Cursors.Hand,
            Foreground = primary ? Brushes.White : Text,
            Background = primary ? Accent : SurfaceHi,
            BorderBrush = primary ? AccentHi : Border,
            BorderThickness = new Thickness(1),
            FontWeight = primary ? FontWeights.Bold : FontWeights.SemiBold,
            Template = RoundedTemplate()
        };
        if (onClick != null) b.Click += onClick;
        return b;
    }

    private static ControlTemplate? _rounded;

    /// <summary>Rounded button template with hover and disabled states.</summary>
    private static ControlTemplate RoundedTemplate()
    {
        if (_rounded != null) return _rounded;
        var t = new ControlTemplate(typeof(Button));
        var border = new FrameworkElementFactory(typeof(System.Windows.Controls.Border), "Bd");
        border.SetValue(System.Windows.Controls.Border.CornerRadiusProperty, new CornerRadius(9));
        border.SetBinding(System.Windows.Controls.Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        border.SetBinding(System.Windows.Controls.Border.BorderBrushProperty, new System.Windows.Data.Binding("BorderBrush") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        border.SetBinding(System.Windows.Controls.Border.BorderThicknessProperty, new System.Windows.Data.Binding("BorderThickness") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        border.SetBinding(System.Windows.Controls.Border.PaddingProperty, new System.Windows.Data.Binding("Padding") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        content.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(content);
        t.VisualTree = border;

        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(UIElement.OpacityProperty, 0.88));
        var disabled = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
        disabled.Setters.Add(new Setter(UIElement.OpacityProperty, 0.45));
        t.Triggers.Add(hover);
        t.Triggers.Add(disabled);
        t.Seal();
        return _rounded = t;
    }

    public static TextBlock Label(string text, double size = 13, Brush? fg = null, FontWeight? weight = null) => new()
    {
        Text = text,
        FontSize = size,
        Foreground = fg ?? Text,
        FontWeight = weight ?? FontWeights.Normal,
        TextWrapping = TextWrapping.Wrap
    };

    public static System.Windows.Controls.Border Card(UIElement child, Thickness? padding = null) => new()
    {
        Background = Surface,
        BorderBrush = Border,
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(12),
        Padding = padding ?? new Thickness(14),
        Child = child
    };

    public static TextBox Input(string text = "", double width = double.NaN) => new()
    {
        Text = text,
        Width = width,
        Padding = new Thickness(8, 6, 8, 6),
        Background = SurfaceHi,
        Foreground = Text,
        CaretBrush = Text,
        BorderBrush = Border,
        BorderThickness = new Thickness(1),
        VerticalContentAlignment = VerticalAlignment.Center
    };

    public static ComboBox Combo(IEnumerable<string> items, int selected = 0, double width = 220)
    {
        var c = new ComboBox { Width = width, Padding = new Thickness(8, 5, 8, 5), HorizontalAlignment = HorizontalAlignment.Left };
        foreach (var i in items) c.Items.Add(i);
        c.SelectedIndex = Math.Clamp(selected, -1, c.Items.Count - 1);
        return c;
    }

    public static CheckBox Check(string text, bool value) => new()
    {
        Content = text,
        IsChecked = value,
        Foreground = Text,
        Margin = new Thickness(0, 4, 0, 4),
        VerticalContentAlignment = VerticalAlignment.Center
    };

    /// <summary>Label on the right, control beside it (RTL row).</summary>
    public static FrameworkElement Row(string label, UIElement control, double labelWidth = 150)
    {
        var g = new Grid { Margin = new Thickness(0, 5, 0, 5) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(labelWidth) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var l = Label(label, 13, Muted);
        l.VerticalAlignment = VerticalAlignment.Center;
        g.Children.Add(l);
        Grid.SetColumn(control, 1);
        g.Children.Add(control);
        return g;
    }

    public static ProgressBar Progress() => new()
    {
        Height = 8,
        Minimum = 0,
        Maximum = 1,
        Foreground = Accent,
        Background = SurfaceHi,
        BorderThickness = new Thickness(0)
    };

    /// <summary>Formats seconds as h:mm:ss.f (Latin digits, LTR) for time fields.</summary>
    public static string FormatTime(double seconds)
    {
        if (double.IsNaN(seconds) || seconds < 0) seconds = 0;
        var ts = TimeSpan.FromSeconds(seconds);
        string frac = ((int)(ts.Milliseconds / 100)).ToString(System.Globalization.CultureInfo.InvariantCulture);
        return ts.TotalHours >= 1
            ? $"{(int)ts.TotalHours}:{ts.Minutes:00}:{ts.Seconds:00}.{frac}"
            : $"{ts.Minutes:00}:{ts.Seconds:00}.{frac}";
    }

    /// <summary>Parses "ss", "mm:ss", "h:mm:ss" with optional fraction; Persian digits accepted.</summary>
    public static bool TryParseTime(string? text, out double seconds)
    {
        seconds = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var sb = new System.Text.StringBuilder();
        foreach (char c in text.Trim())
        {
            if (c >= '۰' && c <= '۹') sb.Append((char)('0' + (c - '۰')));
            else if (c >= '٠' && c <= '٩') sb.Append((char)('0' + (c - '٠')));
            else if (c == '٫' || c == ',') sb.Append('.');
            else sb.Append(c);
        }
        var parts = sb.ToString().Split(':');
        if (parts.Length > 3) return false;
        double total = 0;
        foreach (var part in parts)
        {
            if (!double.TryParse(part, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double v) || v < 0)
                return false;
            total = total * 60 + v;
        }
        seconds = total;
        return true;
    }
}
