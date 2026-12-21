using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Path = System.IO.Path;
using Microsoft.Win32;
using Shamsa.Services;

namespace Shamsa.Views;

/// <summary>
/// Watermark designer: a live preview that mirrors the FFmpeg export (same margin, size and font formulas),
/// where the logo and the text can be dragged with the mouse, nudged with the arrow keys or snapped to a
/// 3×3 grid. Saving always stores the free ("custom") position so the export matches what was seen.
/// </summary>
public sealed class WatermarkEditor : Grid
{
    private enum Layer { Logo, Text }

    private static readonly (string Name, string Hex)[] TextColors =
    {
        ("سفید", "#FFFFFF"), ("مشکی", "#111111"), ("طلایی", "#E5B85B"), ("فیروزه‌ای", "#2DD4BF"), ("قرمز", "#F43F5E"), ("آبی", "#60A5FA")
    };

    private const double SnapPx = 7;
    private const int DefaultSampleWidth = 1920;

    // state (edited copy; written to settings on save)
    private string _text;
    private string _logoPath;
    private int _logoSize, _textSize, _opacity;
    private string _color;
    private bool _shadow;
    private double _lx, _ly, _tx, _ty;
    private Layer _selected;

    // sample frame
    private BitmapSource? _sample;
    private double _sampleAspect = 16 / 9.0;
    private int _sampleWidth = DefaultSampleWidth;

    // preview visuals
    private readonly Border _stageHost = new() { CornerRadius = new CornerRadius(12), ClipToBounds = true, MinHeight = 300 };
    private readonly Canvas _stage = new() { FlowDirection = FlowDirection.LeftToRight, Focusable = true, Background = Brushes.Transparent };
    private readonly Rectangle _frame = new() { RadiusX = 4, RadiusY = 4 };
    private readonly Rectangle _safe = new() { Stroke = ToolUi.Frozen("#66FFFFFF"), StrokeThickness = 1, StrokeDashArray = new DoubleCollection { 4, 4 }, IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    private readonly Line _vGuide = Guide(), _hGuide = Guide();
    private readonly Image _logo = new() { Cursor = Cursors.SizeAll, Stretch = Stretch.Uniform };
    private readonly TextBlock _textBlock = new() { Cursor = Cursors.SizeAll, FontWeight = FontWeights.Bold, FlowDirection = FlowDirection.RightToLeft };
    private readonly Rectangle _selection = new() { Stroke = ToolUi.Gold, StrokeThickness = 1.5, StrokeDashArray = new DoubleCollection { 3, 2 }, IsHitTestVisible = false };
    private readonly TextBlock _empty = new() { Text = "متن یا لوگو را وارد کنید تا پیش‌نمایش ظاهر شود", Foreground = ToolUi.Frozen("#CCFFFFFF"), FontSize = 14, IsHitTestVisible = false, FlowDirection = FlowDirection.RightToLeft };
    private readonly TextBlock _status = ToolUi.Label("", 12, ToolUi.Muted);
    private readonly TextBlock _sampleName = ToolUi.Label("نمونهٔ پیش‌فرض ۱۶:۹", 12, ToolUi.Muted);
    private BitmapImage? _logoBitmap;
    private Rect _frameRect;
    private bool _dragging;
    private Point _dragOffset;

    // controls
    private readonly TextBox _textInput;
    private readonly TextBox _logoInput;
    private readonly RadioButton _pickLogo = new() { Content = "لوگو", GroupName = "wmlayer", Foreground = ToolUi.Text, Margin = new Thickness(0, 0, 14, 0) };
    private readonly RadioButton _pickText = new() { Content = "متن", GroupName = "wmlayer", Foreground = ToolUi.Text };
    private readonly WrapPanel _swatches = new();

    public WatermarkEditor()
    {
        var s = SettingsService.Current;
        _text = s.WatermarkText ?? "";
        _logoPath = s.WatermarkImagePath ?? "";
        _logoSize = s.WatermarkSizePercent;
        _textSize = s.WatermarkTextSizePercent > 0 ? s.WatermarkTextSizePercent : s.WatermarkSizePercent;
        _opacity = s.WatermarkOpacity;
        _color = ConverterService.IsHexColor(s.WatermarkTextColorHex) ? s.WatermarkTextColorHex : "#FFFFFF";
        _shadow = s.WatermarkShadow;
        LoadPlacement(s);

        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(300) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 320 });

        _textInput = ToolUi.Input(_text);
        _logoInput = ToolUi.Input(_logoPath);
        var controls = BuildControls();
        Children.Add(new ScrollViewer { Content = controls, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        var preview = BuildPreview();
        SetColumn(preview, 2);
        Children.Add(preview);

        LoadLogo();
        _selected = _logoBitmap != null ? Layer.Logo : Layer.Text;
        SyncLayerRadio();
        Loaded += (_, _) => Relayout();
    }

    /// <summary>Converts the stored placement (legacy corner presets or free position) into fractions.</summary>
    private void LoadPlacement(AppSettings s)
    {
        if (s.WatermarkPosition == ConverterService.WatermarkCustomPosition)
        {
            (_lx, _ly, _tx, _ty) = (s.WatermarkLogoX, s.WatermarkLogoY, s.WatermarkTextX, s.WatermarkTextY);
            return;
        }
        static (double, double) Corner(int p) => p switch { 0 => (0, 0), 1 => (1, 0), 2 => (0, 1), 4 => (0.5, 0.5), _ => (1, 1) };
        (_lx, _ly) = Corner(s.WatermarkPosition);
        bool hasLogo = File.Exists(s.WatermarkImagePath);
        int tp = s.WatermarkPosition;
        if (hasLogo) { tp = tp is 0 or 2 ? tp + 1 : tp - 1; if (s.WatermarkPosition == 4) tp = 3; }
        (_tx, _ty) = Corner(tp);
    }

    // ================================================================== controls

    private UIElement BuildControls()
    {
        var p = new StackPanel { Margin = new Thickness(0, 0, 4, 0) };
        p.Children.Add(ToolUi.Label("لوگو یا متن را روی پیش‌نمایش با موس بکشید. خروجی دقیقاً همان چیزی است که می‌بینید؛ متن با قلم وزیرمتن و راست‌به‌چپ نوشته می‌شود.", 12.5, ToolUi.Muted));

        p.Children.Add(Section("۱  محتوا"));
        _textInput.TextChanged += (_, _) => { _text = _textInput.Text; if (_text.Trim().Length > 0 && _logoBitmap == null) _selected = Layer.Text; SyncLayerRadio(); Relayout(); };
        p.Children.Add(Caption("متن واترمارک"));
        p.Children.Add(_textInput);

        p.Children.Add(Caption("لوگو (PNG شفاف بهترین نتیجه را می‌دهد)"));
        _logoInput.FlowDirection = FlowDirection.LeftToRight;
        _logoInput.IsReadOnly = true;
        var logoRow = new DockPanel();
        var clear = Small("✕", (_, _) => { _logoPath = ""; _logoInput.Text = ""; LoadLogo(); _selected = Layer.Text; SyncLayerRadio(); Relayout(); });
        clear.ToolTip = "حذف لوگو";
        var browse = Small("انتخاب…", (_, _) =>
        {
            var dlg = new OpenFileDialog { Filter = "تصویر|*.png;*.webp;*.jpg;*.jpeg;*.bmp" };
            if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
            _logoPath = dlg.FileName;
            _logoInput.Text = _logoPath;
            LoadLogo();
            if (_logoBitmap != null) _selected = Layer.Logo;
            SyncLayerRadio();
            Relayout();
        });
        DockPanel.SetDock(clear, Dock.Left);
        DockPanel.SetDock(browse, Dock.Left);
        logoRow.Children.Add(clear);
        logoRow.Children.Add(browse);
        logoRow.Children.Add(_logoInput);
        p.Children.Add(logoRow);

        p.Children.Add(Section("۲  ظاهر"));
        p.Children.Add(SliderRow("اندازهٔ لوگو", 4, 50, _logoSize, "٪ عرض", v => { _logoSize = v; Relayout(); }));
        p.Children.Add(SliderRow("اندازهٔ متن", 4, 50, _textSize, "٪", v => { _textSize = v; Relayout(); }));
        p.Children.Add(SliderRow("پررنگی", 10, 100, _opacity, "٪", v => { _opacity = v; Relayout(); }));
        p.Children.Add(Caption("رنگ متن"));
        foreach (var (name, hex) in TextColors) _swatches.Children.Add(Swatch(name, hex));
        p.Children.Add(_swatches);
        var shadow = ToolUi.Check("سایهٔ نرم پشت متن (خوانایی روی تصویر روشن)", _shadow);
        shadow.Checked += (_, _) => { _shadow = true; Relayout(); };
        shadow.Unchecked += (_, _) => { _shadow = false; Relayout(); };
        p.Children.Add(shadow);

        p.Children.Add(Section("۳  جایگاه"));
        var layerRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
        layerRow.Children.Add(ToolUi.Label("لایهٔ انتخابی:  ", 12.5, ToolUi.Muted));
        _pickLogo.Checked += (_, _) => { if (_logoBitmap != null) { _selected = Layer.Logo; Relayout(); } else SyncLayerRadio(); };
        _pickText.Checked += (_, _) => { _selected = Layer.Text; Relayout(); };
        layerRow.Children.Add(_pickLogo);
        layerRow.Children.Add(_pickText);
        p.Children.Add(layerRow);
        p.Children.Add(PositionGrid());
        p.Children.Add(ToolUi.Label("کلیدهای جهت: جابه‌جایی ظریف · Shift + جهت: جابه‌جایی بیشتر", 11.5, ToolUi.Muted));

        var buttons = new WrapPanel { Margin = new Thickness(0, 16, 0, 0) };
        buttons.Children.Add(ToolUi.Button("ذخیره", primary: true, (_, _) => Save(notify: true)));
        buttons.Children.Add(ToolUi.Button("اعمال روی فایل‌ها…", onClick: (_, _) => ApplyToFiles()));
        foreach (Button b in buttons.Children) b.Margin = new Thickness(0, 0, 8, 8);
        p.Children.Add(buttons);
        return p;
    }

    private UIElement PositionGrid()
    {
        var g = new UniformGrid { Rows = 3, Columns = 3, Width = 150, Height = 96, HorizontalAlignment = HorizontalAlignment.Left, FlowDirection = FlowDirection.LeftToRight };
        string[] tips = { "بالا چپ", "بالا وسط", "بالا راست", "وسط چپ", "مرکز", "وسط راست", "پایین چپ", "پایین وسط", "پایین راست" };
        for (int i = 0; i < 9; i++)
        {
            double fx = (i % 3) / 2.0, fy = (i / 3) / 2.0;
            var dot = new Border { Width = 8, Height = 8, CornerRadius = new CornerRadius(4), Background = ToolUi.Muted };
            var b = new Button
            {
                Content = dot, ToolTip = tips[i], Margin = new Thickness(2), Cursor = Cursors.Hand,
                Background = ToolUi.SurfaceHi, BorderBrush = ToolUi.Border, BorderThickness = new Thickness(1)
            };
            b.Click += (_, _) => { SetSelected(fx, fy); Relayout(); _stage.Focus(); };
            g.Children.Add(b);
        }
        return g;
    }

    private Border Swatch(string name, string hex)
    {
        var b = new Border
        {
            Width = 28, Height = 28, CornerRadius = new CornerRadius(14), Margin = new Thickness(0, 4, 8, 4), Cursor = Cursors.Hand, ToolTip = name,
            Background = ToolUi.Frozen(hex), BorderThickness = new Thickness(2), Tag = hex
        };
        b.MouseLeftButtonUp += (_, _) => { _color = hex; Relayout(); };
        return b;
    }

    private static FrameworkElement SliderRow(string label, int min, int max, int value, string unit, Action<int> changed)
    {
        var row = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
        var l = ToolUi.Label(label, 12.5, ToolUi.Muted);
        l.Width = 82;
        l.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(l, Dock.Left);
        var val = ToolUi.Label($"{value}{unit}".ToPersianDigits(), 12, ToolUi.Text);
        val.Width = 58;
        val.VerticalAlignment = VerticalAlignment.Center;
        val.TextAlignment = TextAlignment.Center;
        DockPanel.SetDock(val, Dock.Right);
        var slider = new Slider { Minimum = min, Maximum = max, Value = Math.Clamp(value, min, max), IsSnapToTickEnabled = true, TickFrequency = 1, VerticalAlignment = VerticalAlignment.Center };
        slider.ValueChanged += (_, e) => { int v = (int)e.NewValue; val.Text = $"{v}{unit}".ToPersianDigits(); changed(v); };
        row.Children.Add(l);
        row.Children.Add(val);
        row.Children.Add(slider);
        return row;
    }

    private static TextBlock Section(string text)
    {
        var t = ToolUi.Label(text, 14, ToolUi.Gold, FontWeights.Bold);
        t.Margin = new Thickness(0, 16, 0, 6);
        return t;
    }

    private static TextBlock Caption(string text)
    {
        var t = ToolUi.Label(text, 12.5, ToolUi.Muted);
        t.Margin = new Thickness(0, 6, 0, 4);
        return t;
    }

    private static Button Small(string text, RoutedEventHandler click)
    {
        var b = ToolUi.Button(text, onClick: click);
        b.Padding = new Thickness(10, 6, 10, 6);
        b.MinWidth = 0;
        b.Margin = new Thickness(0, 0, 6, 0);
        return b;
    }

    private static Line Guide() => new()
    {
        Stroke = ToolUi.Frozen("#FF2DD4BF"), StrokeThickness = 1, StrokeDashArray = new DoubleCollection { 5, 3 }, IsHitTestVisible = false, Visibility = Visibility.Collapsed
    };

    // ================================================================== preview

    private UIElement BuildPreview()
    {
        var dock = new DockPanel();
        var bar = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var pick = Small("نمونهٔ واقعی (عکس یا ویدیو)…", (_, _) => PickSample());
        DockPanel.SetDock(pick, Dock.Right);
        bar.Children.Add(pick);
        var aspects = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (label, ratio) in new[] { ("۱۶:۹", 16 / 9.0), ("۹:۱۶", 9 / 16.0), ("۱:۱", 1.0), ("۴:۵", 4 / 5.0) })
        {
            var r = ratio;
            aspects.Children.Add(Small(label, (_, _) => { _sample = null; _sampleAspect = r; _sampleWidth = r >= 1 ? DefaultSampleWidth : 1080; _sampleName.Text = $"نمونهٔ پیش‌فرض {label}"; Relayout(); }));
        }
        DockPanel.SetDock(aspects, Dock.Right);
        bar.Children.Add(aspects);
        _sampleName.VerticalAlignment = VerticalAlignment.Center;
        _sampleName.TextTrimming = TextTrimming.CharacterEllipsis;
        _sampleName.TextWrapping = TextWrapping.NoWrap;
        bar.Children.Add(_sampleName);
        DockPanel.SetDock(bar, Dock.Top);
        dock.Children.Add(bar);

        DockPanel.SetDock(_status, Dock.Bottom);
        _status.Margin = new Thickness(0, 8, 0, 0);
        dock.Children.Add(_status);

        _stageHost.Background = Checker();
        _stageHost.BorderBrush = ToolUi.Border;
        _stageHost.BorderThickness = new Thickness(1);
        _stageHost.Child = _stage;
        _stageHost.SizeChanged += (_, _) => Relayout();
        _stage.Children.Add(_frame);
        _stage.Children.Add(_safe);
        _stage.Children.Add(_vGuide);
        _stage.Children.Add(_hGuide);
        _stage.Children.Add(_logo);
        _stage.Children.Add(_textBlock);
        _stage.Children.Add(_selection);
        _stage.Children.Add(_empty);
        if (Application.Current?.TryFindResource("UiFont") is FontFamily font) { _textBlock.FontFamily = font; _empty.FontFamily = font; }

        _logo.MouseLeftButtonDown += (_, e) => BeginDrag(Layer.Logo, e);
        _textBlock.MouseLeftButtonDown += (_, e) => BeginDrag(Layer.Text, e);
        _stage.MouseLeftButtonDown += (_, e) =>
        {
            // Clicking empty space in the frame moves the selected layer there (centre under the cursor).
            if (e.Handled || !HasLayer(_selected)) return;
            var pt = e.GetPosition(_stage);
            if (!_frameRect.Contains(pt)) return;
            var size = LayerSize(_selected);
            MoveSelectedTo(pt.X - size.Width / 2, pt.Y - size.Height / 2, snap: true);
            _stage.Focus();
            Relayout();
        };
        _stage.MouseMove += (_, e) =>
        {
            if (!_dragging) return;
            var pt = e.GetPosition(_stage);
            MoveSelectedTo(pt.X - _dragOffset.X, pt.Y - _dragOffset.Y, snap: !Keyboard.IsKeyDown(Key.LeftAlt));
            Relayout();
        };
        _stage.MouseLeftButtonUp += (_, _) => EndDrag();
        _stage.LostMouseCapture += (_, _) => EndDrag();
        _stage.KeyDown += OnStageKey;

        dock.Children.Add(_stageHost);
        return dock;
    }

    private static Brush Checker()
    {
        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(ToolUi.Frozen("#FF0E1830"), null, new RectangleGeometry(new Rect(0, 0, 20, 20))));
        group.Children.Add(new GeometryDrawing(ToolUi.Frozen("#FF132040"), null, new RectangleGeometry(new Rect(0, 0, 10, 10))));
        group.Children.Add(new GeometryDrawing(ToolUi.Frozen("#FF132040"), null, new RectangleGeometry(new Rect(10, 10, 10, 10))));
        var b = new DrawingBrush(group) { TileMode = TileMode.Tile, Viewport = new Rect(0, 0, 20, 20), ViewportUnits = BrushMappingMode.Absolute };
        b.Freeze();
        return b;
    }

    private static Brush DefaultSampleBrush()
    {
        var g = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
        g.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#FF1E3A5F"), 0));
        g.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#FF0F766E"), 0.55));
        g.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#FFE5B85B"), 1));
        g.Freeze();
        return g;
    }

    private void LoadLogo()
    {
        _logoBitmap = null;
        if (string.IsNullOrWhiteSpace(_logoPath) || !File.Exists(_logoPath)) { _logo.Source = null; return; }
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad; // don't keep the file locked
            bmp.UriSource = new Uri(_logoPath);
            bmp.EndInit();
            bmp.Freeze();
            _logoBitmap = bmp;
        }
        catch (Exception ex)
        {
            AppLog.Warn("Watermark logo: " + ex.Message);
            Notifier.Show("این تصویر باز نشد؛ یک فایل PNG یا JPG دیگر انتخاب کنید.");
        }
        _logo.Source = _logoBitmap;
    }

    private async void PickSample()
    {
        var dlg = new OpenFileDialog { Filter = "عکس یا ویدیو|*.png;*.jpg;*.jpeg;*.webp;*.bmp;*.mp4;*.mov;*.mkv;*.webm;*.avi" };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        string file = dlg.FileName;
        string? image = file;
        string? temp = null;
        if (FileKinds.IsVideo(file))
        {
            string? ff = FfmpegManager.GetFfmpegPath();
            if (ff == null) { Notifier.Show("برای نمونه از ویدیو موتور FFmpeg لازم است؛ فعلاً یک عکس انتخاب کنید."); return; }
            temp = Path.Combine(Path.GetTempPath(), "Negarkhaneh", "wm-sample-" + Guid.NewGuid().ToString("N")[..8] + ".png");
            Directory.CreateDirectory(Path.GetDirectoryName(temp)!);
            _sampleName.Text = "در حال گرفتن یک فریم از ویدیو…";
            image = await GrabFrameAsync(ff, file, temp) ? temp : null;
        }
        try
        {
            if (image == null) throw new InvalidDataException("frame");
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.UriSource = new Uri(image);
            bmp.DecodePixelWidth = 1600;
            bmp.EndInit();
            bmp.Freeze();
            var info = MediaProbeService.GetMediaMeta(file);
            _sample = bmp;
            _sampleAspect = bmp.PixelWidth / (double)Math.Max(1, bmp.PixelHeight);
            _sampleWidth = info.Width > 0 ? info.Width : bmp.PixelWidth;
            _sampleName.Text = Path.GetFileName(file);
        }
        catch
        {
            _sampleName.Text = "نمونه باز نشد";
            Notifier.Show("این فایل برای پیش‌نمایش باز نشد.");
        }
        finally
        {
            if (temp != null) try { File.Delete(temp); } catch { }
        }
        Relayout();
    }

    private static async Task<bool> GrabFrameAsync(string ffmpeg, string video, string output)
    {
        try
        {
            var psi = new ProcessStartInfo(ffmpeg) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
            foreach (var a in new[] { "-hide_banner", "-nostdin", "-y", "-ss", "1", "-i", video, "-frames:v", "1", output }) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            if (p == null) return false;
            _ = p.StandardError.ReadToEndAsync();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            try { await p.WaitForExitAsync(cts.Token); }
            catch (OperationCanceledException) { try { p.Kill(true); } catch { } return false; }
            return p.ExitCode == 0 && File.Exists(output);
        }
        catch (Exception ex)
        {
            AppLog.Warn("Watermark sample frame: " + ex.Message);
            return false;
        }
    }

    // ================================================================== geometry

    private double Scale => _frameRect.Width / Math.Max(1, _sampleWidth);
    private double SafeMargin => ConverterService.WatermarkMargin(_sampleWidth) * Scale;

    private bool HasLayer(Layer l) => l == Layer.Logo ? _logoBitmap != null : _text.Trim().Length > 0;

    private Size LayerSize(Layer l)
    {
        if (l == Layer.Logo)
        {
            if (_logoBitmap == null) return Size.Empty;
            double w = Math.Max(16, _sampleWidth * Math.Clamp(_logoSize, 4, 50) / 100.0) * Scale;
            double h = w * _logoBitmap.PixelHeight / Math.Max(1.0, _logoBitmap.PixelWidth);
            return new Size(w, h);
        }
        _textBlock.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return _textBlock.DesiredSize;
    }

    private Point PositionOf(Layer l, Size size)
    {
        double fx = l == Layer.Logo ? _lx : _tx, fy = l == Layer.Logo ? _ly : _ty;
        double m = SafeMargin;
        return new Point(_frameRect.X + m + Math.Max(0, _frameRect.Width - size.Width - 2 * m) * fx,
                         _frameRect.Y + m + Math.Max(0, _frameRect.Height - size.Height - 2 * m) * fy);
    }

    private void MoveSelectedTo(double left, double top, bool snap)
    {
        var size = LayerSize(_selected);
        double m = SafeMargin;
        double freeX = _frameRect.Width - size.Width - 2 * m, freeY = _frameRect.Height - size.Height - 2 * m;
        double fx = freeX > 0 ? (left - _frameRect.X - m) / freeX : 0.5;
        double fy = freeY > 0 ? (top - _frameRect.Y - m) / freeY : 0.5;
        fx = Math.Clamp(fx, 0, 1);
        fy = Math.Clamp(fy, 0, 1);
        if (snap)
        {
            fx = Snap(fx, freeX);
            fy = Snap(fy, freeY);
        }
        SetSelected(fx, fy);
    }

    private static double Snap(double f, double free)
    {
        if (free <= 0) return 0.5;
        foreach (double t in new[] { 0, 0.5, 1 })
            if (Math.Abs(f - t) * free < SnapPx) return t;
        return f;
    }

    private void SetSelected(double fx, double fy)
    {
        if (_selected == Layer.Logo) (_lx, _ly) = (fx, fy);
        else (_tx, _ty) = (fx, fy);
    }

    private void BeginDrag(Layer l, MouseButtonEventArgs e)
    {
        if (!HasLayer(l)) return;
        _selected = l;
        SyncLayerRadio();
        var size = LayerSize(l);
        var pos = PositionOf(l, size);
        var pt = e.GetPosition(_stage);
        _dragOffset = new Point(pt.X - pos.X, pt.Y - pos.Y);
        _dragging = true;
        _stage.CaptureMouse();
        _stage.Focus();
        e.Handled = true;
        Relayout();
    }

    private void EndDrag()
    {
        if (!_dragging) return;
        _dragging = false;
        if (_stage.IsMouseCaptured) _stage.ReleaseMouseCapture();
        Relayout();
    }

    private void OnStageKey(object sender, KeyEventArgs e)
    {
        if (!HasLayer(_selected)) return;
        double step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 0.05 : 0.01;
        double fx = _selected == Layer.Logo ? _lx : _tx, fy = _selected == Layer.Logo ? _ly : _ty;
        switch (e.Key)
        {
            case Key.Left: fx -= step; break;
            case Key.Right: fx += step; break;
            case Key.Up: fy -= step; break;
            case Key.Down: fy += step; break;
            case Key.Tab when _logoBitmap != null && _text.Trim().Length > 0:
                _selected = _selected == Layer.Logo ? Layer.Text : Layer.Logo;
                SyncLayerRadio();
                Relayout();
                e.Handled = true;
                return;
            default: return;
        }
        SetSelected(Math.Clamp(fx, 0, 1), Math.Clamp(fy, 0, 1));
        Relayout();
        e.Handled = true;
    }

    private void SyncLayerRadio()
    {
        if (_selected == Layer.Logo && _logoBitmap == null) _selected = Layer.Text;
        _pickLogo.IsEnabled = _logoBitmap != null;
        _pickLogo.IsChecked = _selected == Layer.Logo;
        _pickText.IsChecked = _selected == Layer.Text;
    }

    /// <summary>Recomputes the frame and places every preview element. Cheap; called on every change.</summary>
    private void Relayout()
    {
        double W = _stageHost.ActualWidth, H = _stageHost.ActualHeight;
        if (W < 10 || H < 10) return;
        double pad = 18;
        double fw = W - 2 * pad, fh = fw / _sampleAspect;
        if (fh > H - 2 * pad) { fh = H - 2 * pad; fw = fh * _sampleAspect; }
        _frameRect = new Rect((W - fw) / 2, (H - fh) / 2, fw, fh);

        _frame.Width = fw; _frame.Height = fh;
        Canvas.SetLeft(_frame, _frameRect.X); Canvas.SetTop(_frame, _frameRect.Y);
        _frame.Fill = _sample != null ? new ImageBrush(_sample) { Stretch = Stretch.UniformToFill } : DefaultSampleBrush();

        double m = SafeMargin;
        _safe.Width = Math.Max(0, fw - 2 * m); _safe.Height = Math.Max(0, fh - 2 * m);
        Canvas.SetLeft(_safe, _frameRect.X + m); Canvas.SetTop(_safe, _frameRect.Y + m);
        _safe.Visibility = _dragging ? Visibility.Visible : Visibility.Collapsed;

        double op = Math.Clamp(_opacity, 10, 100) / 100.0;

        // logo
        bool hasLogo = HasLayer(Layer.Logo);
        _logo.Visibility = hasLogo ? Visibility.Visible : Visibility.Collapsed;
        if (hasLogo)
        {
            var size = LayerSize(Layer.Logo);
            _logo.Width = size.Width; _logo.Height = size.Height;
            _logo.Opacity = op;
            var pos = PositionOf(Layer.Logo, size);
            Canvas.SetLeft(_logo, pos.X); Canvas.SetTop(_logo, pos.Y);
        }

        // text (same pixel size formula as the export, scaled to the preview)
        bool hasText = HasLayer(Layer.Text);
        _textBlock.Visibility = hasText ? Visibility.Visible : Visibility.Collapsed;
        if (hasText)
        {
            _textBlock.Text = _text.Trim();
            _textBlock.FontSize = Math.Max(4, ConverterService.WatermarkFontSize(_sampleWidth, _logoSize, _textSize) * Scale);
            var color = (Color)ColorConverter.ConvertFromString(_color);
            _textBlock.Foreground = new SolidColorBrush(color) { Opacity = op };
            double sd = Math.Max(1, _textBlock.FontSize / 16);
            _textBlock.Effect = _shadow ? new DropShadowEffect { Color = Colors.Black, Opacity = op * 0.6, BlurRadius = 0, ShadowDepth = sd * 1.41, Direction = 315 } : null;
            var size = LayerSize(Layer.Text);
            var pos = PositionOf(Layer.Text, size);
            Canvas.SetLeft(_textBlock, pos.X); Canvas.SetTop(_textBlock, pos.Y);
        }

        // selection + guides
        if (HasLayer(_selected))
        {
            var size = LayerSize(_selected);
            var pos = PositionOf(_selected, size);
            _selection.Visibility = Visibility.Visible;
            _selection.Width = size.Width + 8; _selection.Height = size.Height + 8;
            Canvas.SetLeft(_selection, pos.X - 4); Canvas.SetTop(_selection, pos.Y - 4);
            double fx = _selected == Layer.Logo ? _lx : _tx, fy = _selected == Layer.Logo ? _ly : _ty;
            ShowGuide(_vGuide, _dragging && fx == 0.5, _frameRect.X + fw / 2, _frameRect.Y, _frameRect.X + fw / 2, _frameRect.Bottom);
            ShowGuide(_hGuide, _dragging && fy == 0.5, _frameRect.X, _frameRect.Y + fh / 2, _frameRect.Right, _frameRect.Y + fh / 2);
            string which = _selected == Layer.Logo ? "لوگو" : "متن";
            _status.Text = $"{which} · افقی {Math.Round(fx * 100)}٪ · عمودی {Math.Round(fy * 100)}٪ · عرض نمونه {_sampleWidth} پیکسل".ToPersianDigits();
        }
        else
        {
            _selection.Visibility = Visibility.Collapsed;
            _vGuide.Visibility = _hGuide.Visibility = Visibility.Collapsed;
            _status.Text = "";
        }

        _empty.Visibility = hasLogo || hasText ? Visibility.Collapsed : Visibility.Visible;
        _empty.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Canvas.SetLeft(_empty, _frameRect.X + (fw - _empty.DesiredSize.Width) / 2);
        Canvas.SetTop(_empty, _frameRect.Y + (fh - _empty.DesiredSize.Height) / 2);

        foreach (Border sw in _swatches.Children)
            sw.BorderBrush = string.Equals((string)sw.Tag, _color, StringComparison.OrdinalIgnoreCase) ? ToolUi.Gold : ToolUi.Border;
    }

    private static void ShowGuide(Line l, bool show, double x1, double y1, double x2, double y2)
    {
        l.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        (l.X1, l.Y1, l.X2, l.Y2) = (x1, y1, x2, y2);
    }

    // ================================================================== save / apply

    private bool Save(bool notify)
    {
        string text = _text.Trim();
        string logo = File.Exists(_logoPath) ? _logoPath : "";
        if (text.Length == 0 && logo.Length == 0)
        {
            Notifier.Show("متن یا لوگوی واترمارک را وارد کنید.");
            return false;
        }
        SettingsService.Update(st =>
        {
            st.WatermarkText = text.Length > 200 ? text[..200] : text;
            st.WatermarkImagePath = logo;
            st.WatermarkPosition = ConverterService.WatermarkCustomPosition;
            st.WatermarkOpacity = Math.Clamp(_opacity, 10, 100);
            st.WatermarkSizePercent = Math.Clamp(_logoSize, 4, 50);
            st.WatermarkTextSizePercent = Math.Clamp(_textSize, 4, 50);
            st.WatermarkTextColorHex = _color;
            st.WatermarkShadow = _shadow;
            (st.WatermarkLogoX, st.WatermarkLogoY, st.WatermarkTextX, st.WatermarkTextY) = (_lx, _ly, _tx, _ty);
        });
        if (notify) Notifier.Show("واترمارک ذخیره شد؛ از منوی دایره‌ای، راست‌کلیک اکسپلورر یا دکمهٔ «اعمال روی فایل‌ها» استفاده کنید.");
        return true;
    }

    private void ApplyToFiles()
    {
        if (!Save(notify: false)) return;
        var dlg = new OpenFileDialog { Multiselect = true, Filter = "ویدیو و تصویر|*.mp4;*.mov;*.mkv;*.webm;*.avi;*.png;*.jpg;*.jpeg;*.webp;*.bmp" };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true || dlg.FileNames.Length == 0) return;
        var job = MediaActions.Start("watermark", dlg.FileNames);
        if (job != null) Notifier.Show($"{dlg.FileNames.Length.ToString().ToPersianDigits()} فایل در صف واترمارک قرار گرفت.");
    }
}
