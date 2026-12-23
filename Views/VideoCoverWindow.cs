using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Shamsa.Services;

namespace Shamsa.Views;

/// <summary>
/// Cover of a video: click or drag along the film strip to take one of its own frames, or choose, drop or paste
/// another picture. What the preview shows is what the file gets.
/// </summary>
public sealed class VideoCoverWindow : Window
{
    private const int Thumbs = 10;
    private readonly string _file;
    private MediaStreams _streams = MediaStreams.Empty;
    private double _duration, _time;
    private string? _image, _ffmpeg;
    private bool _touched, _busy, _closed;
    private int _request;
    private CancellationTokenSource? _cts;
    private readonly List<string> _pasted = [];

    private readonly Image _preview = new() { Stretch = Stretch.Uniform };
    private readonly TextBlock _info = ToolUi.Label("در حال خواندن ویدیو…", 12, ToolUi.Muted);
    private readonly TextBlock _source = ToolUi.Label("", 13, ToolUi.Text, FontWeights.SemiBold);
    private readonly Grid _strip = new() { Height = 66, FlowDirection = FlowDirection.LeftToRight, ClipToBounds = true, Cursor = Cursors.Hand, Background = ToolUi.Surface };
    private readonly UniformGrid _thumbs = new() { Rows = 1, Columns = Thumbs };
    private readonly Border _marker = new() { Width = 4, Background = ToolUi.Gold, CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Left, IsHitTestVisible = false };
    private readonly RadioButton _first = Choice("در ایتا، تلگرام و گوشی هم دیده شود (پیشنهادی)", "کاور، لحظهٔ اول فیلم هم می‌شود؛ فیلم یک بار با همان کیفیت از نو ساخته می‌شود و کمی طول می‌کشد.");
    private readonly RadioButton _fast = Choice("سریع، بدون دست زدن به فیلم", "کاور فقط به فایل پیوست می‌شود: در ویندوز و پخش‌کننده‌ها دیده می‌شود، ولی بعضی پیام‌رسان‌ها آن را نشان نمی‌دهند.");
    private readonly ProgressBar _progress = ToolUi.Progress();
    private readonly TextBlock _status = ToolUi.Label("", 12.5, ToolUi.Muted);
    private readonly Button _save, _eitaa, _reveal, _back;
    private readonly DispatcherTimer _later = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private string? _output;

    public static void Open(string file)
    {
        try
        {
            var w = new VideoCoverWindow(file);
            w.Show();
            w.Activate();
        }
        catch (Exception ex)
        {
            AppLog.Error("Cover window failed to open", ex);
            Notifier.Show("باز کردن پنجرهٔ کاور ممکن نشد: " + ex.Message);
        }
    }

    /// <summary>Asks for the video first (hub, radial menu without a file).</summary>
    public static void Pick()
    {
        var open = new Microsoft.Win32.OpenFileDialog { Title = "ویدیویی که کاور می‌خواهد", Filter = "ویدیو|" + string.Join(";", ExplorerMenu.VideoExtensions.Select(e => "*" + e)) };
        if (open.ShowDialog() == true) MediaActions.Start("cover", new[] { open.FileName });
    }

    internal VideoCoverWindow(string file)
    {
        _file = file;
        ToolUi.Style(this);
        Title = "کاور ویدیو — " + System.IO.Path.GetFileName(file);
        Width = 860; Height = 760; MinWidth = 620; MinHeight = 620;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        AllowDrop = true;
        _save = ToolUi.Button("🎬 گذاشتن کاور", primary: true, (_, _) => _ = SaveAsync());
        _eitaa = ToolUi.Button("🟠 آمادهٔ ایتا (زیر ۲۰ مگ)", onClick: (_, _) => _ = SaveAsync(VideoSplit.LimitMb));
        _eitaa.ToolTip = "کاور و کم‌حجم کردن در یک مرحله: کاور، لحظهٔ اول فیلم می‌شود و فایل زیر ۲۰ مگابایت می‌ماند.";
        _eitaa.IsEnabled = false;
        _reveal = ToolUi.Button("نمایش فایل", onClick: (_, _) => { if (_output != null) ShellActions.RevealInExplorer(_output); });
        _back = ToolUi.Button("برگشت به فریم ویدیو", onClick: (_, _) => UseFrame(_time));
        _save.IsEnabled = false;
        _reveal.Visibility = _back.Visibility = Visibility.Collapsed;
        _first.IsChecked = true;
        Content = BuildLayout();
        _later.Tick += (_, _) => { _later.Stop(); _ = ShowAsync(); };
        Loaded += async (_, _) => await InitializeAsync();
        Closing += (_, e) =>
        {
            if (_busy && MessageBox.Show(this, "ساخت فیلم با کاور هنوز تمام نشده است. لغو و بسته شود؟", "کاور ویدیو", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) e.Cancel = true;
        };
        Closed += (_, _) =>
        {
            _closed = true;
            _later.Stop();
            _cts?.Cancel();
            foreach (var p in _pasted) try { File.Delete(p); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        };
        PreviewKeyDown += OnKey;
        DragOver += (_, e) => { e.Effects = Dropped(e) != null ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; };
        Drop += (_, e) => { if (Dropped(e) is { } picture) UseImage(picture); };
    }

    private static string? Dropped(DragEventArgs e) => e.Data.GetData(DataFormats.FileDrop) is string[] files ? files.FirstOrDefault(IsPicture) : null;
    private static bool IsPicture(string f) => FileKinds.Of(f) == FileKind.Image && ConverterService.IsSupported(f, "jpg");

    private static RadioButton Choice(string title, string note)
    {
        var s = new StackPanel { Margin = new Thickness(4, 0, 0, 0) };
        s.Children.Add(ToolUi.Label(title, 13, ToolUi.Text, FontWeights.SemiBold));
        s.Children.Add(ToolUi.Label(note, 12, ToolUi.Muted));
        var r = new RadioButton { Content = s, Foreground = ToolUi.Text, Margin = new Thickness(0, 3, 0, 5), GroupName = "cover" };
        System.Windows.Automation.AutomationProperties.SetName(r, title);
        return r;
    }

    private UIElement BuildLayout()
    {
        var root = new DockPanel { Margin = new Thickness(18) };

        var header = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        header.Children.Add(ToolUi.Label(System.IO.Path.GetFileName(_file), 16, ToolUi.Text, FontWeights.Bold));
        header.Children.Add(_info);
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);

        var footer = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        _progress.Visibility = Visibility.Collapsed;
        footer.Children.Add(_progress);
        _status.Margin = new Thickness(0, 4, 0, 6);
        footer.Children.Add(_status);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        _save.Margin = new Thickness(0);
        buttons.Children.Add(_save);
        buttons.Children.Add(_eitaa);
        buttons.Children.Add(_reveal);
        buttons.Children.Add(ToolUi.Button("بستن", onClick: (_, _) => Close()));
        footer.Children.Add(buttons);
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);

        var modes = new StackPanel();
        modes.Children.Add(_first);
        modes.Children.Add(_fast);
        var card = ToolUi.Card(modes, new Thickness(14, 8, 14, 6));
        card.Margin = new Thickness(0, 12, 0, 0);
        DockPanel.SetDock(card, Dock.Bottom);
        root.Children.Add(card);

        // one row of choices: the film itself, or another picture
        var row = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        var pick = new StackPanel { Orientation = Orientation.Horizontal };
        pick.Children.Add(_back);
        pick.Children.Add(ToolUi.Button("🖼 عکس دیگر…", onClick: (_, _) => PickImage()));
        DockPanel.SetDock(pick, Dock.Right);
        row.Children.Add(pick);
        var step = new StackPanel { Orientation = Orientation.Horizontal, FlowDirection = FlowDirection.LeftToRight, VerticalAlignment = VerticalAlignment.Center };
        step.Children.Add(Small("◀", "فریم قبلی", () => Step(-1)));
        step.Children.Add(Small("▶", "فریم بعدی", () => Step(1)));
        row.Children.Add(step);
        _source.VerticalAlignment = VerticalAlignment.Center;
        _source.Margin = new Thickness(12, 0, 0, 0);
        row.Children.Add(_source);
        DockPanel.SetDock(row, Dock.Bottom);
        root.Children.Add(row);

        _strip.Children.Add(_thumbs);
        _strip.Children.Add(_marker);
        _strip.SizeChanged += (_, _) => PlaceMarker();
        _strip.MouseLeftButtonDown += (_, e) => { _strip.CaptureMouse(); UseFrame(TimeAt(e)); };
        _strip.MouseMove += (_, e) => { if (_strip.IsMouseCaptured) UseFrame(TimeAt(e)); };
        _strip.MouseLeftButtonUp += (_, _) => _strip.ReleaseMouseCapture();
        System.Windows.Automation.AutomationProperties.SetName(_strip, "نوار فریم‌های ویدیو");
        var strip = new Border { Child = _strip, CornerRadius = new CornerRadius(10), BorderBrush = ToolUi.Border, BorderThickness = new Thickness(1), Margin = new Thickness(0, 12, 0, 0) };
        DockPanel.SetDock(strip, Dock.Bottom);
        root.Children.Add(strip);

        root.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(12), BorderBrush = ToolUi.Border, BorderThickness = new Thickness(1), Background = ToolUi.Frozen("#FF050A14"),
            Child = _preview, MinHeight = 160
        });
        return root;
    }

    private static Button Small(string text, string name, Action click)
    {
        var b = ToolUi.Button(text, onClick: (_, _) => click());
        b.MinWidth = 0; b.Padding = new Thickness(10, 6, 10, 6); b.Margin = new Thickness(0, 0, 6, 0); b.ToolTip = name;
        System.Windows.Automation.AutomationProperties.SetName(b, name);
        return b;
    }

    // ------------------------------------------------------------------ choosing

    internal async Task InitializeAsync()
    {
        _ffmpeg = FfmpegManager.GetFfmpegPath(refresh: true);
        if (_ffmpeg == null) { _info.Text = "FFmpeg نصب نیست."; return; }
        _streams = await FfmpegProbe.ProbeAsync(_ffmpeg, _file);
        _duration = _streams.DurationSeconds > 0 ? _streams.DurationSeconds : MediaProbeService.GetMediaMeta(_file).DurationSeconds;
        if (_closed) return;
        if (!_streams.HasVideo) { _info.Text = "این فایل تصویر ندارد یا خراب است."; return; }
        _info.Text = $"مدت {FileKinds.Ltr(ToolUi.FormatTime(_duration))}  ·  {FileKinds.Dimensions(_streams.Width, _streams.Height)}  ·  روی نوار پایین بکشید، یا عکسی را اینجا رها کنید یا بچسبانید (Ctrl+V)";
        _save.IsEnabled = _eitaa.IsEnabled = true;
        await LoadStripAsync();
        if (_closed) return;
        if (!_touched) await ShowAsync();
    }

    private async Task LoadStripAsync()
    {
        var frames = new BitmapImage?[Thumbs];
        using var gate = new SemaphoreSlim(3);
        await Task.WhenAll(Enumerable.Range(0, Thumbs).Select(async i =>
        {
            await gate.WaitAsync();
            try { if (!_closed) frames[i] = await FrameAsync(_duration * (i + 0.5) / Thumbs, "scale=-2:96"); }
            finally { gate.Release(); }
        }));
        if (_closed) return;
        foreach (var f in frames) _thumbs.Children.Add(f != null ? new Image { Source = f, Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center } : new Border());
        if (_touched) return;
        // Start with the liveliest picture instead of a black or empty opening.
        int best = Enumerable.Range(0, Thumbs).MaxBy(i => frames[i] is { } f ? Contrast(f) : -1);
        _time = _duration * (best + 0.5) / Thumbs;
        PlaceMarker();
    }

    /// <summary>Spread of brightness: 0 for a black or single-coloured frame.</summary>
    internal static double Contrast(BitmapSource picture)
    {
        var gray = new FormatConvertedBitmap(picture, PixelFormats.Gray8, null, 0);
        var px = new byte[gray.PixelWidth * gray.PixelHeight];
        gray.CopyPixels(px, gray.PixelWidth, 0);
        if (px.Length == 0) return 0;
        double mean = px.Average(b => (double)b);
        return Math.Sqrt(px.Average(b => (b - mean) * (b - mean)));
    }

    private async Task<BitmapImage?> FrameAsync(double seconds, string scale) => MediaTrimWindow.ToBitmap(await MediaTrimWindow.RunToBytesAsync(_ffmpeg!, new[]
    {
        "-hide_banner", "-nostdin", "-ss", Math.Max(0, seconds).ToString("0.###", CultureInfo.InvariantCulture), "-i", _file, "-map", "0:V:0",
        "-frames:v", "1", "-vf", scale, "-f", "image2pipe", "-c:v", "mjpeg", "-q:v", "3", "pipe:1"
    }));

    private double FrameLength => 1 / (_streams.Fps > 1 ? _streams.Fps : 25);
    private double LastFrame => Math.Max(0, _duration - 2 * FrameLength);
    private double TimeAt(MouseEventArgs e) => e.GetPosition(_strip).X / Math.Max(1, _strip.ActualWidth) * _duration;
    private void Step(int frames) => UseFrame(_time + frames * FrameLength);

    private void UseFrame(double seconds)
    {
        if (_busy || !_streams.HasVideo) return;
        _touched = true;
        _image = null;
        _time = Math.Clamp(seconds, 0, LastFrame);
        PlaceMarker();
        Refresh();
    }

    internal void UseImage(string picture)
    {
        if (_busy || !_streams.HasVideo) return;
        _touched = true;
        _image = picture;
        PlaceMarker();
        Refresh();
    }

    private void Refresh()
    {
        ClearResult();
        _later.Stop();
        _later.Start();
    }

    private void ClearResult() { _status.Text = ""; _reveal.Visibility = Visibility.Collapsed; }

    private void PickImage()
    {
        var open = new Microsoft.Win32.OpenFileDialog { Title = "عکس کاور", Filter = "عکس|*.jpg;*.jpeg;*.png;*.webp;*.bmp;*.tif;*.tiff;*.heic;*.avif" };
        if (open.ShowDialog(this) == true) UseImage(open.FileName);
    }

    private void Paste()
    {
        try
        {
            if (Clipboard.ContainsFileDropList() && Clipboard.GetFileDropList().Cast<string>().FirstOrDefault(IsPicture) is { } file) { UseImage(file); return; }
            if (Clipboard.ContainsImage() && Clipboard.GetImage() is { } picture)
            {
                string dir = Directory.CreateDirectory(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "Negarkhaneh")).FullName;
                string png = System.IO.Path.Combine(dir, "paste_" + Guid.NewGuid().ToString("N")[..8] + ".png");
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(picture));
                using (var s = File.Create(png)) encoder.Save(s);
                _pasted.Add(png);
                UseImage(png);
                return;
            }
            Say("در کلیپ‌بورد عکسی نیست.", ToolUi.Gold);
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            AppLog.Warn("Cover from clipboard: " + ex.Message);
            Say("عکس کلیپ‌بورد خوانده نشد.", ToolUi.Danger);
        }
    }

    private void Say(string text, Brush color) { _status.Foreground = color; _status.Text = text; }

    private void PlaceMarker()
    {
        _marker.Visibility = _image == null && _duration > 0 ? Visibility.Visible : Visibility.Collapsed;
        _back.Visibility = _image != null ? Visibility.Visible : Visibility.Collapsed;
        _source.Text = _image == null ? "فریم " + FileKinds.Ltr(ToolUi.FormatTime(_time)) : _pasted.Contains(_image) ? "عکس کلیپ‌بورد" : "عکس: " + System.IO.Path.GetFileName(_image);
        if (_duration > 0) _marker.Margin = new Thickness(Math.Clamp(_time / _duration * _strip.ActualWidth - 2, 0, Math.Max(0, _strip.ActualWidth - 4)), 0, 0, 0);
    }

    /// <summary>Shows the current choice; an answer that comes after a newer request is dropped.</summary>
    internal async Task ShowAsync()
    {
        if (_ffmpeg == null || _closed) return;
        int mine = ++_request;
        BitmapImage? picture;
        if (_image is { } image)
        {
            var size = await FrameAsync(0, "scale='min(960,iw)':'min(960,ih)':force_original_aspect_ratio=decrease:force_divisible_by=2");
            if (size == null) return;
            var args = new List<string> { "-hide_banner", "-nostdin", "-i", image, "-filter_complex", VideoCover.FitFilter(size.PixelWidth, size.PixelHeight), "-frames:v", "1", "-f", "image2pipe", "-c:v", "png", "pipe:1" };
            picture = MediaTrimWindow.ToBitmap(await MediaTrimWindow.RunToBytesAsync(_ffmpeg, args));
        }
        else picture = await FrameAsync(_time, "scale='min(960,iw)':'min(960,ih)':force_original_aspect_ratio=decrease");
        if (mine != _request || _closed) return;
        if (picture != null) _preview.Source = picture;
        else if (_image != null) { UseFrame(_time); Say("این عکس باز نشد؛ عکس دیگری انتخاب کنید.", ToolUi.Danger); }
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control) { Paste(); e.Handled = true; }
        else if (e.Key is Key.Left or Key.Right && e.OriginalSource is not RadioButton) // the strip runs left to right
        {
            Step((e.Key == Key.Left ? -1 : 1) * (Keyboard.Modifiers == ModifierKeys.Shift ? 25 : 1));
            e.Handled = true;
        }
    }

    // ------------------------------------------------------------------ saving

    private async Task SaveAsync(int limitMb = 0)
    {
        if (_busy) { _cts?.Cancel(); return; }
        _busy = true;
        _cts = new CancellationTokenSource();
        _save.Content = "لغو";
        _eitaa.IsEnabled = false;
        ClearResult();
        _progress.Visibility = Visibility.Visible;
        _progress.Value = 0;
        string doing = limitMb > 0 ? "در حال آماده کردن برای ایتا…" : "در حال گذاشتن کاور…";
        Say(doing, ToolUi.Muted);
        var progress = new Progress<double>(f =>
        {
            if (!_busy) return;
            _progress.Value = f;
            _status.Text = $"{doing} {((int)Math.Round(f * 100)).ToString().ToPersianDigits()}٪";
        });
        var result = await VideoCover.ApplyAsync(new CoverRequest(_file, _time, _image, _first.IsChecked == true, limitMb), progress, _cts.Token);
        _busy = false;
        if (_closed) return;
        _save.Content = "🎬 گذاشتن کاور";
        _eitaa.IsEnabled = true;
        _progress.Visibility = Visibility.Collapsed;
        Say((result.Success ? "✓ " : "") + result.Message + (result.Success ? "  فایل اصلی دست نخورده است." : ""), result.Success ? ToolUi.Success : ToolUi.Danger);
        if (!result.Success) return;
        _output = result.Outputs[0];
        _reveal.Visibility = Visibility.Visible;
        if (!IsActive) Notifier.Show(result.Message, _output);
    }
}
