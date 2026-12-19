using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Shamsa.Services;

namespace Shamsa.Views;

/// <summary>
/// Radial quick-action menu. The ring is built for the selection (see <see cref="DonutMenuCatalog"/>):
/// 3–8 slices, submenus for formats / compression presets / sizes, and a second "more tools" ring.
/// Works by drag &amp; drop (Ctrl+drag files onto a slice; hovering a submenu slice opens it) and by click
/// (keyboard shortcut on selected files). Digits 1–8 pick a slice, Esc goes back or closes.
/// </summary>
public partial class DonutMenuWindow : Window
{
    private sealed class SliceVisual
    {
        public required Border Border;
        public required TextBlock Label;
        public required TextBlock Icon;
        public required ScaleTransform Scale;
        public required TranslateTransform Translate;
        public required DonutItem Item;
        public (double Dx, double Dy) Pull;
    }

    // پالت خوانا و پرکنتراست نگارخانه (کاشی لاجوردی، فیروزه نیشابوری و طلایی روشن)
    private static readonly Brush SliceNormalBg = FrozenGrad("#CE405C80", "#AC102341");
    private static readonly Brush SliceSubmenuBg = FrozenGrad("#DD376390", "#BA112D51");
    private static readonly Brush SliceHoverBg = FrozenGrad("#FF3DA4E6", "#FF1256A7");
    private static readonly Brush SliceBorderHover = Frozen("#FFFFE599");
    private static readonly Brush LabelNormalFg = Frozen("#FFFFFFFF");
    private static readonly Brush SubmenuMarkFg = Frozen("#FFF6D379");

    private static readonly Brush CenterBorderNormal = Frozen("#FFE5B85B");
    private static readonly Brush CenterBorderHover = Frozen("#FF2DD4BF");

    private static readonly Brush ArcActiveBrush = Frozen("#2DD4BF");
    private static readonly Brush ArcDoneBrush = Frozen("#10B981");
    private static readonly Brush ArcErrorBrush = Frozen("#F43F5E");

    private const double RingCenter = 180;
    private const double RingRadius = 118;

    private readonly ConverterService _converter;
    private readonly List<SliceVisual> _slices = new();
    private readonly DispatcherTimer _springTimer = new() { Interval = TimeSpan.FromMilliseconds(520) };
    private Border? _springTarget;
    private bool _springCenter;

    private DonutFace _primary = DonutMenuCatalog.Primary(Array.Empty<string>());
    private DonutFace _tools = DonutMenuCatalog.Tools(Array.Empty<string>());
    private readonly Stack<DonutFace> _submenus = new();
    private bool _showTools;
    private bool _operations;
    private DonutFace Operations()
    {
        var items = new List<DonutItem>();
        if (Files.All(File.Exists))
            items.Add(new("📱","به گوشی","phone","ارسال به گوشی با QR در شبکهٔ محلی"));
        items.Add(new("⧉","کپی مسیر","copypath","کپی مسیر انتخاب‌ها"));
        items.Add(new("📂","در پوشه","reveal","نمایش اولین مورد در اکسپلورر"));
        items.Add(new("＋","افزودن","append","انتخاب فایل‌های بیشتر"));
        items.Add(new("▤","قفسه","shelf","افزودن به قفسه"));
        return new DonutFace(Files.Count == 1 ? Path.GetFileName(Files[0]) : "عملیات", items);
    }
    private bool _isFlipping;
    private DateTime _lastWheelFlip = DateTime.MinValue;
    private string[]? _currentFiles;

    public bool IsShowingProgress { get; private set; }
    public bool IsDemoMode { get; private set; }
    public bool IsShortcutMode { get; private set; }

    private bool IsInteractiveClickMode => IsDemoMode || IsShortcutMode;
    private DonutFace CurrentFace => _submenus.Count > 0 ? _submenus.Peek() : _operations ? Operations() : _showTools && _tools.Items.Count > 0 ? _tools : _primary;
    private IReadOnlyList<string> Files => _currentFiles ?? Array.Empty<string>();

    public event Action<string[]>? SendToShelfRequested;
    public event Action<bool>? BusyChanged;

    public DonutMenuWindow(ConverterService converter)
    {
        InitializeComponent();
        _converter = converter;
        JobQueue.Initialize(_converter);
        SourceInitialized += (_, _) => NativeMethods.MakeToolWindowNoActivate(new WindowInteropHelper(this).Handle);
        _springTimer.Tick += SpringTimer_Tick;
        ProgressRingOverlay.MouseLeftButtonUp += ProgressRing_Click;
        ProgressRingOverlay.ToolTip = "کلیک برای لغو";
        RebuildFaces();
        ApplyFace();
    }

    private static Brush Frozen(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }

    private static Brush FrozenGrad(string topHex, string bottomHex)
    {
        var g = new LinearGradientBrush(
            (Color)ColorConverter.ConvertFromString(topHex),
            (Color)ColorConverter.ConvertFromString(bottomHex),
            new Point(0.2, 0), new Point(0.8, 1));
        g.Freeze();
        return g;
    }

    private static readonly Dictionary<string, Brush> BorderCache = new();

    private static Brush BorderForAction(DonutItem item)
    {
        string key = item.IsSubmenu ? "sub:" + item.Submenu : ConverterService.ParseAction(item.Action).Verb;
        if (BorderCache.TryGetValue(key, out var cached)) return cached;
        string hex = key switch
        {
            "sub:compress" or "sub:compress-more" or "compress" or "zipeach" or "sub:share" => "#CC34D399",
            "sub:convert" or "mp4" or "mkv" or "webm" or "mov" or "gif" or "sub:speed" or "speed" or "join" => "#CC2DD4BF",
            "sub:audio" or "mp3" or "wav" or "m4a" or "flac" or "opus" or "normalize" or "silence" => "#CCFBBF24",
            "png" or "jpg" or "webp" or "avif" or "ico" or "bmp" or "sub:resize" or "resize" or "gray" or "strip" or "rotate"
                or "sub:crop" or "crop" or "watermark" => "#CC38BDF8",
            "trim" or "mute" or "sub:subtitle" or "subburn" or "subsoft" => "#CCF472B6",
            "pdf" or "pdfmerge" or "pdfimages" or "ocr" or "sub:pdfpages" or "pdfsplit" or "pdfrotate" or "pdfextract" or "pdflock" or "pdfunlock" => "#CCF87171",
            _ => "#CCE5B85B"
        };
        return BorderCache[key] = Frozen(hex);
    }

    // ------------------------------------------------------------------ opening

    /// <summary>باز کردن منو در حالت Drag &amp; Drop یا آزمایشی.</summary>
    public void OpenAt(Point cursorPx, bool demoMode = false)
    {
        IsShowingProgress = false;
        IsDemoMode = demoMode;
        IsShortcutMode = false;
        _isFlipping = false;
        _currentFiles = null;
        _operations = false;
        _showTools = false;
        _submenus.Clear();
        RebuildFaces();

        SetCenterCount(demoMode ? "آزمایشی" : null);
        ShowAtCursor(cursorPx, activate: demoMode);
    }

    /// <summary>باز کردن منو با شورتکات صفحه‌کلید روی فایل(های) انتخاب‌شده یا زیر موس (قابل کلیک).</summary>
    public void OpenForFiles(string[] files, Point cursorPx)
    {
        if (files == null || files.Length == 0) return;

        IsShowingProgress = false;
        IsDemoMode = false;
        IsShortcutMode = true;
        _isFlipping = false;
        _currentFiles = files;
        _operations = false;
        _showTools = false;
        _submenus.Clear();
        RebuildFaces();

        SetCenterCount(files.Length == 1 ? "۱ فایل" : $"{ToFa(files.Length)} فایل");
        ShowAtCursor(cursorPx, activate: true);
    }

    private static string ToFa(int n) => DocumentPreviewService.PersianNumber(n);

    private void RebuildFaces()
    {
        _primary = DonutMenuCatalog.Primary(Files);
        _tools = DonutMenuCatalog.Tools(Files);
    }

    private void ShowAtCursor(Point cursorPx, bool activate)
    {
        RootScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        RootScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        RootScale.ScaleX = 1;
        RootScale.ScaleY = 1;

        ProgressRingOverlay.Visibility = Visibility.Collapsed;
        MenuLayer.Visibility = Visibility.Visible;
        MenuLayer.Opacity = 1;
        Root.Opacity = 1;
        ApplyFace();

        var dip = ScreenHelper.PixelsToDip(this, cursorPx);
        var area = ScreenHelper.WorkAreaDipAt(this, cursorPx);
        var pos = ScreenHelper.Clamp(new Point(dip.X - Width / 2, dip.Y - RingCenter), new Size(Width, Height), area);
        Left = pos.X;
        Top = pos.Y;

        if (!IsVisible) Show();
        if (activate) Activate();
        PlayOpenAnimation();
    }

    private void SetCenterCount(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            CenterCount.Text = string.Empty;
            CenterCountBadge.Visibility = Visibility.Collapsed;
        }
        else
        {
            CenterCount.Text = text;
            CenterCountBadge.Visibility = Visibility.Visible;
        }
    }

    public void ShowDemo()
    {
        var screen = System.Windows.Forms.Screen.PrimaryScreen?.WorkingArea ?? new System.Drawing.Rectangle(0, 0, 1280, 720);
        var centerPx = new Point(screen.Left + screen.Width / 2.0, screen.Top + screen.Height / 2.0);
        OpenAt(centerPx, demoMode: true);
    }

    // ------------------------------------------------------------------ building the ring

    private void ChooseTab(object sender)
    {
        if (IsShowingProgress || _isFlipping || sender is not Border { Tag: string tab }) return;
        Navigate(() => {
            _submenus.Clear();
            _operations = tab == "ops";
            _showTools = tab == "tools" && _tools.Items.Count > 0;
        });
    }

    private void SelectTab(object sender, MouseButtonEventArgs e)
    {
        if (IsInteractiveClickMode) ChooseTab(sender);
    }

    private void DragTab(object sender, DragEventArgs e)
    {
        if (_currentFiles == null && GetFiles(e) is { Length: > 0 } paths)
        {
            _currentFiles = paths;
            RebuildFaces();
            SetCenterCount(ToFa(paths.Length) + " فایل");
        }
        if (_currentFiles != null) ChooseTab(sender);
        e.Effects = DragDropEffects.None;
        e.Handled = true;
    }

    private void ApplyFace()
    {
        var face = CurrentFace;
        CenterTitle.Text = face.Title;
        OpsTab.Background = _operations ? SliceHoverBg : Brushes.Transparent;
        ToolsTab.Background = _showTools && !_operations ? SliceHoverBg : Brushes.Transparent;
        ToolsTab.Opacity = _tools.Items.Count > 0 ? 1 : .45;
        MainTab.Background = !_operations && !_showTools ? SliceHoverBg : Brushes.Transparent;
        SetDefaultHint();

        SliceLayer.Children.Clear();
        _slices.Clear();
        int n = Math.Max(1, face.Items.Count);
        double size = n <= 5 ? 84 : n == 6 ? 80 : n == 7 ? 74 : 68;
        double labelSize = n <= 6 ? 12 : 11;
        var sliceStyle = (Style)FindResource("SliceStyle");
        var iconStyle = (Style)FindResource("SliceIcon");
        var labelStyle = (Style)FindResource("SliceLabel");

        for (int i = 0; i < face.Items.Count; i++)
        {
            var item = face.Items[i];
            double angle = (-90 + i * 360.0 / n) * Math.PI / 180.0;
            double cx = RingCenter + RingRadius * Math.Cos(angle);
            double cy = RingCenter + RingRadius * Math.Sin(angle);

            var icon = new TextBlock { Style = iconStyle, Text = item.Icon, FontSize = n <= 6 ? 20 : 18 };
            var label = new TextBlock { Style = labelStyle, Text = item.Label, FontSize = labelSize, MaxWidth = size - 10, TextTrimming = TextTrimming.CharacterEllipsis };
            var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, IsHitTestVisible = false };
            stack.Children.Add(icon);
            stack.Children.Add(label);
            if (item.IsSubmenu)
                stack.Children.Add(new TextBlock { Text = "•••", FontSize = 8, Foreground = SubmenuMarkFg, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 1, 0, 0), IsHitTestVisible = false });

            var scale = new ScaleTransform(1, 1);
            var translate = new TranslateTransform(0, 0);
            var group = new TransformGroup();
            group.Children.Add(scale);
            group.Children.Add(translate);

            var border = new Border
            {
                Style = sliceStyle,
                Width = size,
                Height = size,
                CornerRadius = new CornerRadius(size / 2),
                Background = item.IsSubmenu ? SliceSubmenuBg : SliceNormalBg,
                BorderBrush = BorderForAction(item),
                Child = stack,
                Tag = item,
                RenderTransform = group,
                ToolTip = item.Tooltip
            };
            Canvas.SetLeft(border, cx - size / 2);
            Canvas.SetTop(border, cy - size / 2);
            border.Drop += Slice_Drop;
            border.DragEnter += Slice_DragEnter;
            border.DragLeave += Slice_DragLeave;
            border.DragOver += Slice_DragOver;
            border.MouseEnter += Slice_MouseEnter;
            border.MouseLeave += Slice_MouseLeave;
            border.MouseLeftButtonUp += Slice_MouseLeftButtonUp;

            SliceLayer.Children.Add(border);
            _slices.Add(new SliceVisual
            {
                Border = border, Label = label, Icon = icon, Scale = scale, Translate = translate, Item = item,
                Pull = ((RingCenter - cx) * 0.42, (RingCenter - cy) * 0.42)
            });
        }
    }

    private void SetDefaultHint()
    {
        if (_submenus.Count > 0) CenterHint.Text = "وسط ⟵ بازگشت";
        else if (IsInteractiveClickMode) CenterHint.Text = _operations ? "Tab · بازگشت" : "Alt · به گوشی";
        else CenterHint.Text = IsInteractiveClickMode ? "۱ تا " + ToFa(_slices.Count == 0 ? CurrentFace.Items.Count : _slices.Count) + " انتخاب" : string.Empty;
    }

    private void PlayOpenAnimation()
    {
        if (!SettingsService.Current.DonutAnimations)
        {
            RootScale.ScaleX = 1;
            RootScale.ScaleY = 1;
            Root.Opacity = 1;
            return;
        }

        var hubEase = new BackEase { Amplitude = 0.28, EasingMode = EasingMode.EaseOut };
        var hubAnim = new DoubleAnimation(0.72, 1, TimeSpan.FromMilliseconds(165)) { EasingFunction = hubEase };
        RootScale.BeginAnimation(ScaleTransform.ScaleXProperty, hubAnim);
        RootScale.BeginAnimation(ScaleTransform.ScaleYProperty, hubAnim);
        Root.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(120)));
        AnimateSlicesIn();
    }

    private void AnimateSlicesIn()
    {
        if (!SettingsService.Current.DonutAnimations) return;
        for (int i = 0; i < _slices.Count; i++)
        {
            var s = _slices[i];
            var delay = TimeSpan.FromMilliseconds(i * 20);
            var dur = TimeSpan.FromMilliseconds(210);
            var ease = new BackEase { Amplitude = 0.34, EasingMode = EasingMode.EaseOut };
            s.Translate.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(s.Pull.Dx, 0, dur) { BeginTime = delay, EasingFunction = ease });
            s.Translate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(s.Pull.Dy, 0, dur) { BeginTime = delay, EasingFunction = ease });
            var sc = new DoubleAnimation(0.5, 1, dur) { BeginTime = delay, EasingFunction = ease };
            s.Scale.BeginAnimation(ScaleTransform.ScaleXProperty, sc);
            s.Scale.BeginAnimation(ScaleTransform.ScaleYProperty, sc);
        }
    }

    // ------------------------------------------------------------------ navigation (flip, submenu, back)

    /// <summary>
    /// چرخش به حلقهٔ «ابزار بیشتر» — فقط با فرمان مستقیم کاربر (Tab، اسکرول موس یا کلیک مرکز)؛
    /// داخل زیرمنو همین فرمان به حلقهٔ قبلی برمی‌گردد.
    /// </summary>
    public void FlipFace()
    {
        if (_isFlipping || IsShowingProgress) return;
        if (_submenus.Count > 0) { Navigate(() => _submenus.Pop()); return; }
        Navigate(() => {
            if (_operations) { _operations = _showTools = false; }
            else if (!_showTools && _tools.Items.Count > 0) _showTools = true;
            else _operations = true;
        });
    }

    private void OpenSubmenu(DonutItem item)
    {
        if (item.Submenu == null) return;
        var face = DonutMenuCatalog.Submenu(item.Submenu, Files);
        if (face == null) return;
        Navigate(() => _submenus.Push(face));
    }

    /// <summary>Coin-flip transition around a state change (instant when animations are off).</summary>
    private void Navigate(Action change)
    {
        _springTimer.Stop();
        if (!SettingsService.Current.DonutAnimations || !IsVisible)
        {
            change();
            ApplyFace();
            return;
        }

        _isFlipping = true;
        var shrink = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(90)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } };
        shrink.Completed += (_, _) =>
        {
            change();
            ApplyFace();
            if (!IsVisible) { _isFlipping = false; return; }
            var expand = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(130)) { EasingFunction = new BackEase { Amplitude = 0.25, EasingMode = EasingMode.EaseOut } };
            expand.Completed += (_, _) => _isFlipping = false;
            RootScale.BeginAnimation(ScaleTransform.ScaleXProperty, expand);
            AnimateSlicesIn();
        };
        RootScale.BeginAnimation(ScaleTransform.ScaleXProperty, shrink);
    }

    // ------------------------------------------------------------------ hover & drag feedback

    private static string[]? GetFiles(DragEventArgs e) =>
        e.Data.GetDataPresent(DataFormats.FileDrop) ? e.Data.GetData(DataFormats.FileDrop) as string[] : null;

    private void Window_DragEnter(object sender, DragEventArgs e)
    {
        if (IsShowingProgress) { e.Effects = DragDropEffects.None; e.Handled = true; return; }
        if (_currentFiles == null && GetFiles(e) is { Length: > 0 } files)
        {
            _currentFiles = files;
            _submenus.Clear();
            _showTools = false;
            RebuildFaces();
            SetCenterCount(files.Length == 1 ? "۱ فایل" : $"{ToFa(files.Length)} فایل");
            ApplyFace();
            AnimateSlicesIn();
        }
        e.Effects = DragDropEffects.None;
        e.Handled = true;
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = DragDropEffects.None;
        e.Handled = true;
    }

    private SliceVisual? VisualOf(object sender) => _slices.FirstOrDefault(s => ReferenceEquals(s.Border, sender));

    private void HighlightSlice(SliceVisual slice)
    {
        slice.Border.Background = SliceHoverBg;
        slice.Border.BorderBrush = SliceBorderHover;
        AnimateSliceScale(slice, 1.14);
        foreach (var other in _slices)
            if (!ReferenceEquals(other, slice)) AnimateSliceScale(other, 0.94);
        CenterHint.Text = slice.Item.Tooltip;
        _ = ShowEstimateAsync(slice);
    }

    // ------------------------------------------------------------------ size estimate on hover

    private string[]? _dragFiles;
    private readonly Dictionary<string, string> _estimateCache = new();

    /// <summary>While a compress option is under the pointer, the centre shows the expected output size.</summary>
    private async Task ShowEstimateAsync(SliceVisual slice)
    {
        var (verb, _) = ConverterService.ParseAction(slice.Item.Action);
        var files = _currentFiles ?? _dragFiles;
        if (verb != "compress" || slice.Item.IsSubmenu || files == null || files.Length == 0) return;
        string key = slice.Item.Action + "|" + string.Join("|", files);
        if (!_estimateCache.TryGetValue(key, out var text))
        {
            string action = slice.Item.Action;
            text = await Task.Run(() => EstimateText(files, action));
            _estimateCache[key] = text;
        }
        // still the same slice under the pointer?
        if (text.Length > 0 && _slices.Contains(slice) && ReferenceEquals(slice.Border.Background, SliceHoverBg))
            CenterHint.Text = slice.Item.Tooltip + "\n" + text;
    }

    private static string EstimateText(string[] files, string action)
    {
        try
        {
            var (_, preset) = ConverterService.ParseAction(action);
            var opts = ConverterService.ApplyPreset(SettingsService.Current.Compression, preset);
            long orig = 0, est = 0;
            int counted = 0;
            foreach (var f in ConverterService.ExpandInputs(files, action).Take(40))
            {
                var meta = MediaProbeService.GetMediaMeta(f);
                var e = ConverterService.EstimateCompressedOutput(f, meta, opts);
                if (e.OrigBytes <= 0) continue;
                orig += e.OrigBytes;
                est += Math.Min(e.EstimatedBytes, e.OrigBytes);
                counted++;
            }
            if (counted == 0 || orig <= 0) return string.Empty;
            return $"≈ {FileKinds.Ltr(FileKinds.FormatSize(est))} (از {FileKinds.Ltr(FileKinds.FormatSize(orig))})";
        }
        catch { return string.Empty; }
    }

    private void Slice_MouseEnter(object sender, MouseEventArgs e)
    {
        if (!IsInteractiveClickMode || IsShowingProgress || VisualOf(sender) is not { } slice) return;
        HighlightSlice(slice);
    }

    private void Slice_MouseLeave(object sender, MouseEventArgs e)
    {
        if (!IsInteractiveClickMode || IsShowingProgress) return;
        ResetAllSlices();
    }

    private void Slice_DragEnter(object sender, DragEventArgs e)
    {
        if (IsShowingProgress || VisualOf(sender) is not { } slice) return;
        _dragFiles = GetFiles(e);
        bool ok = _dragFiles != null;
        if (ok)
        {
            HighlightSlice(slice);
            if (slice.Item.IsSubmenu)
            {
                // spring-loaded: holding the files over a submenu slice opens it
                _springTarget = slice.Border;
                _springCenter = false;
                _springTimer.Stop();
                _springTimer.Start();
            }
        }
        e.Effects = ok ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void Slice_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = !IsShowingProgress && GetFiles(e) != null ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void Slice_DragLeave(object sender, DragEventArgs e)
    {
        if (ReferenceEquals(_springTarget, sender)) { _springTimer.Stop(); _springTarget = null; }
        ResetAllSlices();
        e.Handled = true;
    }

    private void SpringTimer_Tick(object? sender, EventArgs e)
    {
        _springTimer.Stop();
        if (IsShowingProgress || _isFlipping) return;
        if (_springCenter)
        {
            _springCenter = false;
            if (_submenus.Count > 0) Navigate(() => _submenus.Pop());
            return;
        }
        if (_springTarget != null && VisualOf(_springTarget) is { Item.IsSubmenu: true } slice)
        {
            _springTarget = null;
            OpenSubmenu(slice.Item);
        }
    }

    private void AnimateSliceScale(SliceVisual slice, double target)
    {
        var anim = new DoubleAnimation(target, TimeSpan.FromMilliseconds(105)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        slice.Scale.BeginAnimation(ScaleTransform.ScaleXProperty, anim);
        slice.Scale.BeginAnimation(ScaleTransform.ScaleYProperty, anim);
    }

    private void ResetAllSlices()
    {
        foreach (var s in _slices)
        {
            s.Border.Background = s.Item.IsSubmenu ? SliceSubmenuBg : SliceNormalBg;
            s.Border.BorderBrush = BorderForAction(s.Item);
            s.Label.Foreground = LabelNormalFg;
            AnimateSliceScale(s, 1.0);
        }
        SetDefaultHint();
    }

    private void Center_MouseEnter(object sender, MouseEventArgs e)
    {
        if (!IsInteractiveClickMode || IsShowingProgress) return;
        CenterHub.BorderBrush = CenterBorderHover;
    }

    private void Center_MouseLeave(object sender, MouseEventArgs e)
    {
        if (!IsInteractiveClickMode || IsShowingProgress) return;
        CenterHub.BorderBrush = CenterBorderNormal;
    }

    private void Center_DragEnter(object sender, DragEventArgs e)
    {
        if (!IsShowingProgress)
        {
            CenterHub.BorderBrush = CenterBorderHover;
            if (_submenus.Count > 0)
            {
                // holding the files over the centre inside a submenu goes back one ring
                _springCenter = true;
                _springTarget = null;
                _springTimer.Stop();
                _springTimer.Start();
            }
        }
        e.Effects = DragDropEffects.None;
        e.Handled = true;
    }

    private void Center_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = DragDropEffects.None;
        e.Handled = true;
    }

    private void Center_DragLeave(object sender, DragEventArgs e)
    {
        CenterHub.BorderBrush = CenterBorderNormal;
        if (_springCenter) { _springTimer.Stop(); _springCenter = false; }
        e.Handled = true;
    }

    private void Center_Drop(object sender, DragEventArgs e)
    {
        e.Effects = DragDropEffects.None;
        e.Handled = true;
        HideMenu();
    }

    private void Center_MouseUp(object sender, MouseButtonEventArgs e) => FlipFace();

    private void Window_Deactivated(object sender, EventArgs e)
    {
        if (IsInteractiveClickMode && !IsShowingProgress)
            HideMenu();
    }

    // ------------------------------------------------------------------ choosing a slice

    private async void Slice_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!IsInteractiveClickMode || IsShowingProgress || VisualOf(sender) is not { } slice) return;
        await ChooseAsync(slice.Item, _currentFiles, fromDrop: false);
    }

    private async void Slice_Drop(object sender, DragEventArgs e)
    {
        if (IsShowingProgress || VisualOf(sender) is not { } slice) return;
        var files = GetFiles(e);
        e.Effects = files is { Length: > 0 } ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
        if (files == null || files.Length == 0) return;
        _springTimer.Stop();

        try
        {
            await Dispatcher.Yield(DispatcherPriority.Background);
            await ChooseAsync(slice.Item, files, fromDrop: true);
        }
        catch (Exception ex)
        {
            AppLog.Error("Donut drop action failed", ex);
            Notifier.Show("خطا در اجرای عملیات: " + ex.Message);
        }
    }

    private async Task ChooseAsync(DonutItem item, string[]? files, bool fromDrop)
    {
        if (IsDemoMode)
        {
            if (item.IsSubmenu) { OpenSubmenu(item); return; }
            await RunDemoAsync(item);
            return;
        }

        if (files == null || files.Length == 0) return;

        if (item.IsSubmenu)
        {
            // A drop on a submenu slice keeps the files and switches to click mode for the second choice.
            _currentFiles = files;
            if (fromDrop)
            {
                IsShortcutMode = true;
                Activate();
            }
            OpenSubmenu(item);
            return;
        }

        IsShortcutMode = false;
        ResetAllSlices();
        await RunActionAsync(item.Action, files);
    }

    private async Task RunDemoAsync(DonutItem item)
    {
        EnterProgressMode("آزمایش " + item.Label);
        try
        {
            for (int p = 5; p <= 100; p += 5)
            {
                UpdateProgressArc(p / 100.0);
                ProgressPercentText.Text = $"{p}٪";
                await Task.Delay(35);
            }
            await FinishProgressRingAsync(success: true);
        }
        finally
        {
            IsShowingProgress = false;
            HideMenu();
        }
    }

    private async Task RunActionAsync(string action, string[] files)
    {
        switch (action)
        {
            case "phone":
                HideMenu();
                new PhoneWindow(files).Show();
                return;
            case "append":
                var cursor = System.Windows.Forms.Cursor.Position;
                HideMenu();
                var picker = new Microsoft.Win32.OpenFileDialog { Multiselect = true };
                OpenForFiles(picker.ShowDialog() == true ? files.Concat(picker.FileNames).Distinct(StringComparer.OrdinalIgnoreCase).ToArray() : files, new Point(cursor.X,cursor.Y));
                return;
            case "reveal":
                HideMenu();
                try { System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + files[0] + "\""); }
                catch { Notifier.Show("پوشه باز نشد."); }
                return;
            case "shelf":
                HideMenu();
                SendToShelfRequested?.Invoke(files);
                return;

            case "copypath":
                HideMenu();
                bool copied = ShellActions.TrySetClipboardText(string.Join(Environment.NewLine, files));
                Notifier.Show(copied ? $"مسیر {files.Length} مورد در کلیپ‌بورد کپی شد." : "کلیپ‌بورد در دسترس نبود.");
                return;

        }

        string label = ConverterService.ActionLabel(action);
        int ahead = JobQueue.PendingCount;
        if (MediaActions.NeedsPrompt(action, files))
        {
            // dialogs cannot sit under a topmost, non-activating ring: close it first
            HideMenu();
            var queued = MediaActions.Start(action, files);
            if (queued != null && ahead > 0) Notifier.Show($"«{label}» به صف اضافه شد ({ToFa(ahead)} کار جلوتر است).");
            return;
        }

        var job = MediaActions.Start(action, files);
        if (job == null) { HideMenu(); return; }
        if (ahead > 0)
        {
            HideMenu();
            Notifier.Show($"«{label}» به صف اضافه شد ({ToFa(ahead)} کار جلوتر است). صف کارها در منوی سینی است.");
            return;
        }

        // The ring follows this job; clicking it cancels. The job keeps running in the queue either way.
        EnterProgressMode(label);
        BusyChanged?.Invoke(true);
        _ringJob = job;
        string shortLabel = ShortLabel(action);
        void OnJobChanged(MediaJob j) => Dispatcher.BeginInvoke(() =>
        {
            if (!ReferenceEquals(_ringJob, j) || j.IsFinished) return;
            UpdateProgressArc(j.Progress);
            ProgressPercentText.Text = $"{(int)Math.Round(j.Progress * 100)}٪";
            ProgressLabelText.Text = j.FileCount > 1 ? $"{ToFa(Math.Min(j.FileIndex + 1, j.FileCount))} از {ToFa(j.FileCount)}" : shortLabel;
        });
        job.Changed += OnJobChanged;
        try
        {
            var result = await job.Completion;
            await FinishProgressRingAsync(result.Success);
        }
        finally
        {
            job.Changed -= OnJobChanged;
            _ringJob = null;
            BusyChanged?.Invoke(false);
            IsShowingProgress = false;
            HideMenu();
        }
    }

    private MediaJob? _ringJob;

    private void ProgressRing_Click(object sender, MouseButtonEventArgs e)
    {
        if (_ringJob is { IsFinished: false } job)
        {
            e.Handled = true;
            ProgressLabelText.Text = "در حال لغو…";
            job.Cancel();
        }
    }

    private static string ShortLabel(string action)
    {
        var (verb, preset) = ConverterService.ParseAction(action);
        if (verb == "compress") return "کم‌حجم‌سازی";
        if (preset != null && ConverterService.PresetLabels.TryGetValue(preset, out var p)) return p;
        return verb.Length <= 5 ? verb.ToUpperInvariant() : ConverterService.ActionLabel(verb);
    }

    // ------------------------------------------------------------------ progress ring

    private void EnterProgressMode(string label)
    {
        IsShowingProgress = true;
        IsDemoMode = false;
        IsShortcutMode = false;
        _springTimer.Stop();

        MenuLayer.Visibility = Visibility.Collapsed;
        ProgressRingOverlay.Visibility = Visibility.Visible;
        ProgressArcPath.Stroke = ArcActiveBrush;
        ProgressPercentText.Foreground = Frozen("#FFF6D379");
        ProgressPercentText.Text = "0٪";
        ProgressLabelText.Text = label;
        UpdateProgressArc(0.03);

        var pop = new DoubleAnimation(0.76, 1.0, TimeSpan.FromMilliseconds(160))
        {
            EasingFunction = new BackEase { Amplitude = 0.28, EasingMode = EasingMode.EaseOut }
        };
        ProgressScale.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
        ProgressScale.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
    }

    private void UpdateProgressArc(double fraction)
    {
        double clamped = Math.Clamp(fraction, 0.001, 0.999);
        double angleRad = (clamped * 360.0 - 90.0) * Math.PI / 180.0;
        const double radius = 62.0;
        const double center = 68.0;
        double x = center + radius * Math.Cos(angleRad);
        double y = center + radius * Math.Sin(angleRad);

        ProgressArcSegment.IsLargeArc = clamped > 0.5;
        ProgressArcSegment.Point = new Point(x, y);
    }

    private async Task FinishProgressRingAsync(bool success)
    {
        UpdateProgressArc(0.999);
        ProgressArcPath.Stroke = success ? ArcDoneBrush : ArcErrorBrush;
        ProgressPercentText.Foreground = success ? ArcDoneBrush : ArcErrorBrush;
        ProgressPercentText.Text = success ? "✓" : "✕";
        ProgressLabelText.Text = success ? "انجام شد" : "خطا";

        var pulse = new DoubleAnimation(0.92, 1.08, TimeSpan.FromMilliseconds(175))
        {
            AutoReverse = true,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        ProgressScale.BeginAnimation(ScaleTransform.ScaleXProperty, pulse);
        ProgressScale.BeginAnimation(ScaleTransform.ScaleYProperty, pulse);

        await Task.Delay(850);
    }

    public void HideMenu()
    {
        if (IsShowingProgress) return;
        _isFlipping = false;
        _springTimer.Stop();
        _springTarget = null;
        _springCenter = false;
        IsDemoMode = false;
        IsShortcutMode = false;
        _currentFiles = null;
        _dragFiles = null;
        if (_estimateCache.Count > 64) _estimateCache.Clear();
        _submenus.Clear();
        _operations = false;
        _showTools = false;
        RootScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        RootScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        RootScale.ScaleX = 1;
        RootScale.ScaleY = 1;
        CenterHub.BorderBrush = CenterBorderNormal;
        ProgressRingOverlay.Visibility = Visibility.Collapsed;
        MenuLayer.Visibility = Visibility.Visible;
        if (IsVisible) Hide();
        RebuildFaces();
        ApplyFace();
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (IsInteractiveClickMode && !IsShowingProgress && !e.IsRepeat && key is Key.LeftAlt or Key.RightAlt or Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift)
        {
            e.Handled = true;
            ChooseTab(key is Key.LeftAlt or Key.RightAlt ? OpsTab : key is Key.LeftCtrl or Key.RightCtrl ? ToolsTab : MainTab);
            return;
        }
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            if (_submenus.Count > 0 && !IsShowingProgress) { Navigate(() => _submenus.Pop()); return; }
            IsDemoMode = false;
            IsShortcutMode = false;
            HideMenu();
        }
        else if (e.Key == Key.Tab || e.Key == Key.Back)
        {
            e.Handled = true;
            FlipFace();
        }
        else if (IsInteractiveClickMode && !IsShowingProgress && DigitOf(e.Key) is int d && d >= 1 && d <= _slices.Count)
        {
            e.Handled = true;
            _ = ChooseAsync(_slices[d - 1].Item, _currentFiles, fromDrop: false);
        }
    }

    private static int? DigitOf(Key key) => key switch
    {
        >= Key.D1 and <= Key.D9 => key - Key.D0,
        >= Key.NumPad1 and <= Key.NumPad9 => key - Key.NumPad0,
        _ => null
    };

    private void Window_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        // جلوگیری از چرخش دوتایی با تاچ‌پد
        if ((DateTime.UtcNow - _lastWheelFlip).TotalMilliseconds < 240) return;
        _lastWheelFlip = DateTime.UtcNow;
        if (_submenus.Count > 0) return; // wheel only switches the main rings
        FlipFace();
    }
}
