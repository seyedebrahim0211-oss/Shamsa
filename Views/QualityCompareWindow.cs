using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Shamsa.Services;
using Shamsa.Services.Transfer;

namespace Shamsa.Views;

/// <summary>Before and after of the chosen files on top of each other, with a divider to drag, zoom and a live quality slider.</summary>
internal sealed class QualityCompareWindow : Window
{
    readonly IReadOnlyList<string> _files;
    readonly CompressionSettings _settings;
    readonly Action<int> _useQuality;
    readonly Grid _stage = new() { ClipToBounds = true, Background = ToolUi.Frozen("#FF060C1A"), FlowDirection = FlowDirection.LeftToRight, Cursor = Cursors.SizeAll };
    readonly Image _before = Picture(), _after = Picture();
    readonly Grid _afterLayer = new() { IsHitTestVisible = false };
    readonly ScaleTransform _zoom = new(1, 1);
    readonly TranslateTransform _move = new();
    readonly Border _divider = new() { Width = 3, Background = Brushes.White, HorizontalAlignment = HorizontalAlignment.Left, IsHitTestVisible = false };
    readonly Border _knob = new() { Width = 34, Height = 34, CornerRadius = new CornerRadius(17), Background = Brushes.White, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
    readonly TextBlock _title = ToolUi.Label("", 14, ToolUi.Text, FontWeights.SemiBold), _sizes = ToolUi.Label("", 13, ToolUi.AccentHi, FontWeights.SemiBold), _state = ToolUi.Label("", 13, ToolUi.Text);
    readonly TextBlock _qualityText = ToolUi.Label("", 13, ToolUi.Gold, FontWeights.Bold);
    readonly Slider _quality, _position;
    readonly StackPanel _positionRow;
    readonly System.Windows.Threading.DispatcherTimer _later = new() { Interval = TimeSpan.FromMilliseconds(350) };
    CancellationTokenSource? _work;
    int _index;
    double _split = .5;
    Point? _drag;
    bool _dragDivider;

    static Image Picture()
    {
        var i = new Image { Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapScalingMode(i, BitmapScalingMode.HighQuality);
        return i;
    }

    public QualityCompareWindow(IReadOnlyList<string> files, int start, CompressionSettings settings, Action<int> useQuality)
    {
        _files = files; _index = Math.Clamp(start, 0, files.Count - 1); _settings = settings.Clone(); _useQuality = useQuality;
        Title = "مقایسهٔ قبل و بعد — نگارخانه";
        Width = 1080; Height = 760; MinWidth = 720; MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ToolUi.Style(this);

        // ---- the two pictures
        var transform = new TransformGroup { Children = { _zoom, _move } };
        foreach (var i in new[] { _before, _after }) { i.RenderTransform = transform; i.RenderTransformOrigin = new Point(.5, .5); }
        _afterLayer.Children.Add(_after); // clipped as a layer, so the divider stays put while the picture is moved
        _stage.Children.Add(_before);
        _stage.Children.Add(_afterLayer);
        _stage.Children.Add(_divider);
        _knob.Child = new TextBlock { Text = "⟷", Foreground = ToolUi.Bg, FontSize = 17, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        _stage.Children.Add(_knob);
        _stage.Children.Add(Badge("قبل", HorizontalAlignment.Left));
        _stage.Children.Add(Badge("بعد", HorizontalAlignment.Right));
        _state.FlowDirection = FlowDirection.RightToLeft;
        var stateBox = new Border { Background = ToolUi.Frozen("#D90B1426"), CornerRadius = new CornerRadius(12), Padding = new Thickness(16, 8, 16, 8), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 18), MaxWidth = 620, Child = _state, IsHitTestVisible = false };
        stateBox.SetBinding(VisibilityProperty, new System.Windows.Data.Binding(nameof(TextBlock.Text)) { Source = _state, Converter = new HasText() });
        _stage.Children.Add(stateBox);
        _stage.SizeChanged += (_, _) => PlaceDivider();
        _stage.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount == 2) { SetZoom(_zoom.ScaleX > 1.01 ? 1 : 3, e.GetPosition(_stage)); return; }
            _drag = e.GetPosition(_stage);
            // At normal size the whole picture is visible: dragging anywhere moves the divider.
            _dragDivider = _zoom.ScaleX < 1.01 || Math.Abs(_drag.Value.X - _split * _stage.ActualWidth) < 24;
            _stage.CaptureMouse();
            Drag(e.GetPosition(_stage));
        };
        _stage.MouseMove += (_, e) =>
        {
            var p = e.GetPosition(_stage);
            if (_drag != null) Drag(p);
            else _stage.Cursor = _zoom.ScaleX < 1.01 || Math.Abs(p.X - _split * _stage.ActualWidth) < 24 ? Cursors.SizeWE : Cursors.SizeAll;
        };
        _stage.MouseLeftButtonUp += (_, _) => { _drag = null; _stage.ReleaseMouseCapture(); };
        _stage.MouseWheel += (_, e) => { SetZoom(_zoom.ScaleX * (e.Delta > 0 ? 1.25 : .8), e.GetPosition(_stage)); e.Handled = true; };

        // ---- controls
        _quality = new Slider { Minimum = 15, Maximum = 95, TickFrequency = 5, IsSnapToTickEnabled = true, Width = 230, Value = _settings.QualityPercent, FlowDirection = FlowDirection.LeftToRight, VerticalAlignment = VerticalAlignment.Center };
        System.Windows.Automation.AutomationProperties.SetName(_quality, "درجهٔ کیفیت");
        _position = new Slider { Minimum = 0, Maximum = 1, Value = .5, Width = 230, FlowDirection = FlowDirection.LeftToRight, VerticalAlignment = VerticalAlignment.Center };
        System.Windows.Automation.AutomationProperties.SetName(_position, "لحظهٔ ویدیو");
        _later.Tick += (_, _) => { _later.Stop(); _ = LoadAsync(); };
        _quality.ValueChanged += (_, _) => { _settings.QualityPercent = (int)_quality.Value; _settings.Preset = 4; ShowQuality(); Later(); };
        _position.ValueChanged += (_, _) => Later();
        ShowQuality();

        static StackPanel Labeled(string text, UIElement control, UIElement? extra = null)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 22, 0) };
            var l = ToolUi.Label(text, 13, ToolUi.Muted); l.VerticalAlignment = VerticalAlignment.Center; l.Margin = new Thickness(0, 0, 8, 0);
            row.Children.Add(l); row.Children.Add(control);
            if (extra != null) row.Children.Add(extra);
            return row;
        }
        _qualityText.VerticalAlignment = VerticalAlignment.Center; _qualityText.Margin = new Thickness(8, 0, 0, 0);
        _positionRow = Labeled("لحظهٔ ویدیو:", _position);
        var controls = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        controls.Children.Add(Labeled("کیفیت:", _quality, _qualityText));
        controls.Children.Add(_positionRow);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        if (files.Count > 1)
        {
            buttons.Children.Add(ToolUi.Button("فایل قبلی", false, (_, _) => Step(-1)));
            buttons.Children.Add(ToolUi.Button("فایل بعدی", false, (_, _) => Step(1)));
        }
        buttons.Children.Add(ToolUi.Button("همین کیفیت خوب است", true, (_, _) => { _useQuality((int)_quality.Value); Close(); }));
        buttons.Children.Add(ToolUi.Button("بستن", false, (_, _) => Close()));

        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        DockPanel.SetDock(_sizes, Dock.Right);
        _sizes.Margin = new Thickness(14, 0, 0, 0);
        head.Children.Add(_sizes);
        _title.TextWrapping = TextWrapping.NoWrap; _title.TextTrimming = TextTrimming.CharacterEllipsis;
        head.Children.Add(_title);

        var bottom = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        DockPanel.SetDock(buttons, Dock.Bottom);
        buttons.Margin = new Thickness(0, 12, 0, 0);
        bottom.Children.Add(buttons);
        bottom.Children.Add(controls);

        var hint = ToolUi.Label("خط وسط را بکشید · چرخ موس یا دو کلیک: بزرگ‌نمایی · هنوز چیزی ذخیره نشده است", 12, ToolUi.Muted);
        hint.Margin = new Thickness(0, 6, 0, 0);
        var root = new DockPanel { Margin = new Thickness(18) };
        DockPanel.SetDock(head, Dock.Top); root.Children.Add(head);
        DockPanel.SetDock(bottom, Dock.Bottom); root.Children.Add(bottom);
        DockPanel.SetDock(hint, Dock.Bottom); root.Children.Add(hint);
        root.Children.Add(new Border { BorderBrush = ToolUi.Border, BorderThickness = new Thickness(1), Child = _stage });
        Content = root;

        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Close(); } };
        Loaded += (_, _) => _ = LoadAsync();
        Closed += (_, _) => { _later.Stop(); _work?.Cancel(); };
    }

    sealed class HasText : System.Windows.Data.IValueConverter
    {
        public object Convert(object value, Type t, object p, System.Globalization.CultureInfo c) => string.IsNullOrEmpty(value as string) ? Visibility.Collapsed : Visibility.Visible;
        public object ConvertBack(object value, Type t, object p, System.Globalization.CultureInfo c) => throw new NotSupportedException();
    }

    static Border Badge(string text, HorizontalAlignment side) => new()
    {
        Background = ToolUi.Frozen("#CC0B1426"), CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 4, 12, 5), Margin = new Thickness(12),
        HorizontalAlignment = side, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false, Child = ToolUi.Label(text, 13, ToolUi.Text, FontWeights.SemiBold)
    };

    void ShowQuality() => _qualityText.Text = FileKinds.Ltr($"{(int)_quality.Value}%");
    void Later() { _later.Stop(); _later.Start(); }

    void Step(int by)
    {
        _index = (_index + by + _files.Count) % _files.Count;
        _before.Source = _after.Source = null;
        SetZoom(1, new Point());
        _ = LoadAsync();
    }

    internal async Task LoadAsync()
    {
        _work?.Cancel();
        var cts = _work = new CancellationTokenSource();
        string file = _files[_index];
        bool video = FileKinds.Of(file) == FileKind.Video;
        _title.Text = (_files.Count > 1 ? $"({_index + 1}/{_files.Count})  " : "") + Path.GetFileName(file);
        _positionRow.Visibility = video ? Visibility.Visible : Visibility.Collapsed;
        _state.Text = video ? "در حال فشردن یک ثانیه از ویدیو…" : "در حال فشردن آزمایشی…";
        try
        {
            var pair = await QualityPreview.CreateAsync(file, _settings.Clone(), _position.Value, cts.Token);
            if (cts.IsCancellationRequested) return;
            _before.Source = pair.Before;
            _after.Source = pair.After;
            _state.Text = "";
            ShowSizes(pair.OriginalBytes, pair.AfterBytes, false);
            if (pair.AfterBytes > 0) return;
            _sizes.Text = "در حال محاسبهٔ حجم…";
            var size = await CompressionEstimator.MeasureAsync(file, _settings.Clone(), cts.Token);
            if (!cts.IsCancellationRequested) ShowSizes(pair.OriginalBytes, size.EstimatedBytes, true);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            AppLog.Warn("Quality comparison: " + ex.Message);
            if (cts.IsCancellationRequested) return;
            _before.Source = _after.Source = null;
            _sizes.Text = "";
            _state.Text = ex is InvalidOperationException ? ex.Message : "این فایل برای مقایسه باز نشد.";
        }
    }

    void ShowSizes(long from, long to, bool about)
    {
        if (to <= 0 || from <= 0) { _sizes.Text = TransferProtocol.Size(from); return; }
        int saved = (int)Math.Round((from - to) * 100.0 / from);
        _sizes.Text = $"از {TransferProtocol.Size(from)} به {(about ? "حدود " : "")}{TransferProtocol.Size(to)}  ·  " + (saved > 0 ? $"{TransferProtocol.Fa(saved)} درصد کمتر" : "کم‌حجم‌تر نمی‌شود");
    }

    // ------------------------------------------------------------------ divider, zoom and move

    void PlaceDivider()
    {
        double w = _stage.ActualWidth, h = _stage.ActualHeight, x = _split * w;
        _divider.Margin = new Thickness(Math.Max(0, x - 1.5), 0, 0, 0);
        _knob.Margin = new Thickness(Math.Clamp(x - 17, 0, Math.Max(0, w - 34)), 0, 0, 0);
        _afterLayer.Clip = new RectangleGeometry(new Rect(x, 0, Math.Max(0, w - x), h));
    }

    void Drag(Point p)
    {
        if (_drag is not { } from) return;
        if (_dragDivider) { _split = Math.Clamp(p.X / Math.Max(1, _stage.ActualWidth), 0, 1); PlaceDivider(); }
        else { _move.X += p.X - from.X; _move.Y += p.Y - from.Y; Limit(); }
        _drag = p;
    }

    void SetZoom(double scale, Point at)
    {
        scale = Math.Clamp(scale, 1, 12);
        double k = scale / _zoom.ScaleX, cx = at.X - _stage.ActualWidth / 2, cy = at.Y - _stage.ActualHeight / 2;
        (_move.X, _move.Y) = (cx - (cx - _move.X) * k, cy - (cy - _move.Y) * k); // the spot under the mouse stays there
        _zoom.ScaleX = _zoom.ScaleY = scale;
        // Real pixels instead of a softened picture, otherwise the artefacts one is looking for disappear.
        foreach (var i in new[] { _before, _after }) RenderOptions.SetBitmapScalingMode(i, scale > 4 ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.HighQuality);
        Limit();
    }

    void Limit()
    {
        double x = _stage.ActualWidth * (_zoom.ScaleX - 1) / 2, y = _stage.ActualHeight * (_zoom.ScaleY - 1) / 2;
        _move.X = Math.Clamp(_move.X, -x, x);
        _move.Y = Math.Clamp(_move.Y, -y, y);
    }
}
