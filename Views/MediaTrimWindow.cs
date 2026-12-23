using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using LibVLCSharp.Shared;
using Shamsa.Services;

namespace Shamsa.Views;

/// <summary>
/// Trim a video or audio file: live preview (LibVLC), a timeline with film-strip frames or the waveform,
/// draggable start/end handles, fast lossless or frame-accurate cuts, removing the middle part and audio fades.
/// Keys: Space play/pause, I / O set start / end, ← → move 1 s (Shift: 0.1 s), Home / End.
/// </summary>
public sealed class MediaTrimWindow : Window
{
    private readonly string _file;
    private readonly bool _isVideo;
    private MediaStreams _streams = MediaStreams.Empty;
    private double _duration;
    private double _start;
    private double _end;
    private double _playhead;
    private bool _playSelectionOnly;

    // player
    private LibVLC? _vlc;
    private LibVLCSharp.Shared.MediaPlayer? _player;
    private Media? _media;
    private readonly Image _fallbackFrame = new() { Stretch = Stretch.Uniform };
    private DateTime _lastSeek = DateTime.MinValue;
    private readonly DispatcherTimer _frameTimer = new() { Interval = TimeSpan.FromMilliseconds(160) };

    // timeline
    private readonly Grid _timeline = new() { Height = 74, FlowDirection = FlowDirection.LeftToRight, ClipToBounds = true, Cursor = Cursors.IBeam };
    private readonly Grid _strip = new();
    private readonly Canvas _overlay = new() { Background = Brushes.Transparent };
    private readonly Rectangle _dimLeft = new() { Fill = ToolUi.Frozen("#B3050A14") };
    private readonly Rectangle _dimRight = new() { Fill = ToolUi.Frozen("#B3050A14") };
    private readonly Border _selection = new() { BorderBrush = ToolUi.Gold, BorderThickness = new Thickness(0, 3, 0, 3) };
    private readonly Border _startHandle = Handle();
    private readonly Border _endHandle = Handle();
    private readonly Rectangle _playLine = new() { Width = 2, Fill = Brushes.White, IsHitTestVisible = false };
    private enum DragTarget { None, Start, End, Playhead, Range }
    private DragTarget _drag;
    private double _dragOffset;

    // controls
    private readonly TextBox _startBox = TimeBox();
    private readonly TextBox _endBox = TimeBox();
    private readonly TextBlock _lengthText = ToolUi.Label(string.Empty, 13, ToolUi.Gold, FontWeights.Bold);
    private readonly TextBlock _timeText = ToolUi.Label("00:00.0", 13, ToolUi.Text);
    private readonly TextBlock _info = ToolUi.Label("در حال خواندن فایل…", 12, ToolUi.Muted);
    private readonly Button _playButton;
    private readonly RadioButton _fast = new() { Content = "سریع و بدون افت کیفیت (برش روی نزدیک‌ترین کی‌فریم)", Foreground = ToolUi.Text, Margin = new Thickness(0, 2, 0, 2) };
    private readonly RadioButton _precise = new() { Content = "دقیق تا یک فریم (کدگذاری دوباره، کندتر)", Foreground = ToolUi.Text, Margin = new Thickness(0, 2, 0, 2) };
    private readonly CheckBox _removeSel = new() { Content = "حذف بخش انتخاب‌شده (نگه‌داشتن ابتدا و انتها)", Foreground = ToolUi.Text, Margin = new Thickness(0, 6, 0, 2) };
    private readonly CheckBox _fade = new() { Content = "محو تدریجی صدا در ابتدا و انتها", Foreground = ToolUi.Text, Margin = new Thickness(0, 2, 0, 2) };
    private readonly ProgressBar _progress = ToolUi.Progress();
    private readonly TextBlock _status = ToolUi.Label(string.Empty, 12, ToolUi.Muted);
    private readonly Button _save;
    private readonly Button _reveal;
    private CancellationTokenSource? _cts;
    private string? _lastOutput;
    private bool _busy;

    public static void Open(string file)
    {
        try
        {
            var w = new MediaTrimWindow(file);
            w.Show();
            w.Activate();
        }
        catch (Exception ex)
        {
            AppLog.Error("Trim window failed to open", ex);
            Notifier.Show("باز کردن پنجرهٔ برش ممکن نشد: " + ex.Message);
        }
    }

    private MediaTrimWindow(string file)
    {
        _file = file;
        _isVideo = FileKinds.IsVideo(file);
        ToolUi.Style(this);
        Title = (_isVideo ? "برش ویدیو — " : "برش صوت — ") + System.IO.Path.GetFileName(file);
        Width = _isVideo ? 900 : 820;
        Height = _isVideo ? 760 : 560;
        MinWidth = 640;
        MinHeight = _isVideo ? 600 : 500;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        _playButton = ToolUi.Button("▶ پخش", onClick: (_, _) => TogglePlay(selectionOnly: false));
        _save = ToolUi.Button("✂ برش و ذخیره", primary: true, (_, _) => _ = SaveAsync());
        _reveal = ToolUi.Button("نمایش فایل", onClick: (_, _) => { if (_lastOutput != null) ShellActions.RevealInExplorer(_lastOutput); });
        _reveal.Visibility = Visibility.Collapsed;
        _save.IsEnabled = false;

        Content = BuildLayout();

        _frameTimer.Tick += (_, _) => { _frameTimer.Stop(); _ = UpdateFallbackFrameAsync(); };
        Loaded += async (_, _) => await InitializeAsync();
        Closed += (_, _) => Cleanup();
        PreviewKeyDown += OnKey;
    }

    private static Border Handle() => new()
    {
        Width = 12,
        Background = ToolUi.Gold,
        CornerRadius = new CornerRadius(4),
        Cursor = Cursors.SizeWE,
        Child = new Rectangle { Width = 2, Height = 22, Fill = ToolUi.Frozen("#AA0B1426"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
    };

    private static TextBox TimeBox() => new()
    {
        Width = 96,
        FlowDirection = FlowDirection.LeftToRight,
        TextAlignment = TextAlignment.Center,
        Background = ToolUi.SurfaceHi,
        Foreground = ToolUi.Text,
        BorderBrush = ToolUi.Border,
        CaretBrush = ToolUi.Text,
        Padding = new Thickness(4, 5, 4, 5),
        FontFamily = new FontFamily("Consolas"),
        FontSize = 14
    };

    private UIElement BuildLayout()
    {
        var root = new Grid { Margin = new Thickness(18) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                 // header
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // preview
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                 // timeline
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                 // transport
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                 // options
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                 // footer

        var header = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        header.Children.Add(ToolUi.Label(System.IO.Path.GetFileName(_file), 16, ToolUi.Text, FontWeights.Bold));
        header.Children.Add(_info);
        Grid.SetRow(header, 0);
        root.Children.Add(header);

        // preview
        var previewHost = new Grid { Background = ToolUi.Frozen("#FF050A14") };
        if (_isVideo)
        {
            previewHost.Children.Add(_fallbackFrame);
        }
        else
        {
            previewHost.Children.Add(new TextBlock
            {
                Text = "🎵", FontSize = 64, Foreground = ToolUi.Frozen("#552DD4BF"),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            });
        }
        var previewBorder = new Border
        {
            CornerRadius = new CornerRadius(12), ClipToBounds = true, BorderBrush = ToolUi.Border, BorderThickness = new Thickness(1),
            Child = previewHost, MinHeight = _isVideo ? 240 : 90, Margin = new Thickness(0, 0, 0, 12)
        };
        _previewHost = previewHost;
        Grid.SetRow(previewBorder, 1);
        root.Children.Add(previewBorder);

        // timeline
        _strip.Background = ToolUi.Surface;
        _timeline.Children.Add(_strip);
        _overlay.Children.Add(_dimLeft);
        _overlay.Children.Add(_dimRight);
        _overlay.Children.Add(_selection);
        _overlay.Children.Add(_startHandle);
        _overlay.Children.Add(_endHandle);
        _overlay.Children.Add(_playLine);
        _timeline.Children.Add(_overlay);
        _timeline.SizeChanged += (_, _) => LayoutTimeline();
        _overlay.MouseLeftButtonDown += Timeline_MouseDown;
        _overlay.MouseMove += Timeline_MouseMove;
        _overlay.MouseLeftButtonUp += Timeline_MouseUp;
        var timelineBorder = new Border
        {
            CornerRadius = new CornerRadius(10), ClipToBounds = true, BorderBrush = ToolUi.Border, BorderThickness = new Thickness(1),
            Child = _timeline
        };
        Grid.SetRow(timelineBorder, 2);
        root.Children.Add(timelineBorder);

        // transport
        var transport = new DockPanel { Margin = new Thickness(0, 10, 0, 0), LastChildFill = false };
        var left = new StackPanel { Orientation = Orientation.Horizontal };
        _playButton.Margin = new Thickness(0);
        left.Children.Add(_playButton);
        left.Children.Add(ToolUi.Button("▶ بخش انتخابی", onClick: (_, _) => TogglePlay(selectionOnly: true)));
        _timeText.VerticalAlignment = VerticalAlignment.Center;
        _timeText.Margin = new Thickness(12, 0, 0, 0);
        _timeText.FlowDirection = FlowDirection.LeftToRight;
        _timeText.FontFamily = new FontFamily("Consolas");
        left.Children.Add(_timeText);
        DockPanel.SetDock(left, Dock.Left);
        transport.Children.Add(left);

        var marks = new StackPanel { Orientation = Orientation.Horizontal };
        marks.Children.Add(ToolUi.Button("شروع از اینجا (I)", onClick: (_, _) => SetStart(_playhead)));
        marks.Children.Add(ToolUi.Button("پایان اینجا (O)", onClick: (_, _) => SetEnd(_playhead)));
        DockPanel.SetDock(marks, Dock.Right);
        transport.Children.Add(marks);
        Grid.SetRow(transport, 3);
        root.Children.Add(transport);

        // range + options
        var options = new Grid { Margin = new Thickness(0, 12, 0, 0) };
        options.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        options.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var range = new StackPanel { Margin = new Thickness(0, 0, 18, 0) };
        range.Children.Add(Row("شروع", _startBox));
        range.Children.Add(Row("پایان", _endBox));
        var lenRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        lenRow.Children.Add(ToolUi.Label("مدت خروجی: ", 13, ToolUi.Muted));
        _lengthText.FlowDirection = FlowDirection.LeftToRight;
        lenRow.Children.Add(_lengthText);
        range.Children.Add(lenRow);
        _startBox.LostFocus += (_, _) => CommitBox(_startBox, isStart: true);
        _endBox.LostFocus += (_, _) => CommitBox(_endBox, isStart: false);
        _startBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) { CommitBox(_startBox, true); e.Handled = true; } };
        _endBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) { CommitBox(_endBox, false); e.Handled = true; } };
        options.Children.Add(ToolUi.Card(range));

        var modes = new StackPanel();
        modes.Children.Add(ToolUi.Label("روش برش", 13, ToolUi.Gold, FontWeights.Bold));
        modes.Children.Add(_fast);
        modes.Children.Add(_precise);
        modes.Children.Add(_removeSel);
        modes.Children.Add(_fade);
        _removeSel.Checked += (_, _) => { _precise.IsChecked = true; UpdateLength(); };
        _removeSel.Unchecked += (_, _) => UpdateLength();
        _fade.Checked += (_, _) => _precise.IsChecked = true;
        _fast.Checked += (_, _) => { _removeSel.IsChecked = false; _fade.IsChecked = false; };
        var modesCard = ToolUi.Card(modes);
        modesCard.Margin = new Thickness(12, 0, 0, 0);
        Grid.SetColumn(modesCard, 1);
        options.Children.Add(modesCard);
        Grid.SetRow(options, 4);
        root.Children.Add(options);

        // footer
        var footer = new StackPanel { Margin = new Thickness(0, 14, 0, 0) };
        _progress.Visibility = Visibility.Collapsed;
        footer.Children.Add(_progress);
        _status.Margin = new Thickness(0, 6, 0, 8);
        footer.Children.Add(_status);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left };
        _save.Margin = new Thickness(0);
        buttons.Children.Add(_save);
        buttons.Children.Add(_reveal);
        buttons.Children.Add(ToolUi.Button("بستن", onClick: (_, _) => Close()));
        footer.Children.Add(buttons);
        Grid.SetRow(footer, 5);
        root.Children.Add(footer);
        return root;
    }

    private Grid _previewHost = new();

    private static UIElement Row(string label, Control box)
    {
        var p = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
        var l = ToolUi.Label(label, 13, ToolUi.Muted);
        l.Width = 50;
        l.VerticalAlignment = VerticalAlignment.Center;
        p.Children.Add(l);
        p.Children.Add(box);
        return p;
    }

    // ------------------------------------------------------------------ init

    private async Task InitializeAsync()
    {
        string? ffmpeg = FfmpegManager.GetFfmpegPath(refresh: true);
        if (ffmpeg == null)
        {
            _info.Text = "FFmpeg نصب نیست.";
            return;
        }

        _streams = await FfmpegProbe.ProbeAsync(ffmpeg, _file);
        _duration = _streams.DurationSeconds;
        if (_duration <= 0) _duration = MediaProbeService.GetMediaMeta(_file).DurationSeconds;
        if (_duration <= 0)
        {
            _info.Text = "مدت فایل خوانده نشد؛ فایل پشتیبانی نمی‌شود یا خراب است.";
            return;
        }

        _start = 0;
        _end = _duration;
        var parts = new List<string> { "مدت " + ToolUi.FormatTime(_duration) };
        if (_streams.HasVideo) parts.Add($"{FileKinds.Dimensions(_streams.Width, _streams.Height)} · {_streams.VideoCodec?.ToUpperInvariant()}");
        if (_streams.HasAudio) parts.Add("صدا " + _streams.AudioCodec?.ToUpperInvariant());
        else if (_isVideo) parts.Add("بدون صدا");
        parts.Add(FileKinds.FormatSize(new FileInfo(_file).Length));
        _info.Text = string.Join("  ·  ", parts);
        _fade.IsEnabled = _streams.HasAudio;

        // Short files default to a frame-accurate cut; long ones to the instant lossless cut.
        if (_duration < 20 * 60) _precise.IsChecked = true; else _fast.IsChecked = true;

        _save.IsEnabled = true;
        UpdateFields();
        LayoutTimeline();
        InitPlayer();
        _ = LoadStripAsync(ffmpeg);
        if (_isVideo && _player == null) _ = UpdateFallbackFrameAsync();
    }

    private void InitPlayer()
    {
        if (!VlcManager.IsAvailable) return; // still frames until the user installs the player (play button)
        try
        {
            VlcManager.Initialize();
            _vlc = new LibVLC("--quiet", "--no-video-title-show", "--no-sub-autodetect-file", "--no-metadata-network-access");
            _player = new LibVLCSharp.Shared.MediaPlayer(_vlc) { EnableHardwareDecoding = true };
            _media = new Media(_vlc, new Uri(_file));
            _media.AddOption(":start-paused");
            _player.TimeChanged += (_, e) => Dispatcher.BeginInvoke(() => OnPlayerTime(e.Time / 1000.0));
            _player.EndReached += (_, _) => Dispatcher.BeginInvoke(() => SetPlayingUi(false));

            if (_isVideo)
            {
                // The native video surface exists only once the view is loaded; attach and start then.
                var view = new LibVLCSharp.WPF.VideoView();
                view.Loaded += (_, _) =>
                {
                    if (_player == null || view.MediaPlayer != null) return;
                    view.MediaPlayer = _player;
                    _player.Play(_media!);
                };
                _previewHost.Children.Clear();
                _previewHost.Children.Add(view);
            }
            else
            {
                _player.Play(_media);
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("Trim preview player unavailable, using still frames: " + ex.Message);
            try { _player?.Dispose(); } catch { }
            _player = null;
        }
    }

    private async Task LoadStripAsync(string ffmpeg)
    {
        try
        {
            if (_isVideo)
            {
                const int count = 12;
                var images = new Image?[count];
                using var gate = new SemaphoreSlim(3);
                var tasks = Enumerable.Range(0, count).Select(async i =>
                {
                    await gate.WaitAsync();
                    try
                    {
                        double t = _duration * (i + 0.5) / count;
                        var bytes = await RunToBytesAsync(ffmpeg, new[]
                        {
                            "-hide_banner", "-nostdin", "-ss", t.ToString("0.###", CultureInfo.InvariantCulture), "-i", _file,
                            "-frames:v", "1", "-vf", "scale=-2:72", "-f", "image2pipe", "-c:v", "mjpeg", "-q:v", "6", "pipe:1"
                        });
                        var bmp = ToBitmap(bytes);
                        if (bmp != null) await Dispatcher.InvokeAsync(() => images[i] = new Image { Source = bmp, Stretch = Stretch.UniformToFill });
                    }
                    finally { gate.Release(); }
                });
                await Task.WhenAll(tasks);
                var grid = new UniformGrid { Rows = 1, Columns = count, Opacity = 0.9 };
                foreach (var img in images) grid.Children.Add((UIElement?)img ?? new Border());
                _strip.Children.Add(grid);
            }
            else
            {
                var bytes = await RunToBytesAsync(ffmpeg, new[]
                {
                    "-hide_banner", "-nostdin", "-i", _file, "-filter_complex",
                    "aformat=channel_layouts=mono,showwavespic=s=1600x140:colors=0x2DD4BF", "-frames:v", "1",
                    "-f", "image2pipe", "-c:v", "png", "pipe:1"
                });
                var bmp = ToBitmap(bytes);
                if (bmp != null)
                {
                    _strip.Children.Add(new Image { Source = bmp, Stretch = Stretch.Fill, Margin = new Thickness(0, 6, 0, 6) });
                    _previewHost.Children.Add(new Image { Source = bmp, Stretch = Stretch.Fill, Opacity = 0.55, Margin = new Thickness(16) });
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("Trim timeline images failed: " + ex.Message);
        }
    }

    internal static BitmapImage? ToBitmap(byte[]? bytes)
    {
        if (bytes is not { Length: > 0 }) return null;
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = new MemoryStream(bytes);
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch { return null; }
    }

    internal static async Task<byte[]?> RunToBytesAsync(string ffmpeg, IEnumerable<string> args)
    {
        var psi = new ProcessStartInfo
        {
            FileName = ffmpeg, CreateNoWindow = true, UseShellExecute = false,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi);
        if (p == null) return null;
        _ = p.StandardError.ReadToEndAsync();
        using var ms = new MemoryStream();
        var copy = p.StandardOutput.BaseStream.CopyToAsync(ms);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        try
        {
            await p.WaitForExitAsync(timeout.Token);
            await copy;
        }
        catch (OperationCanceledException)
        {
            try { p.Kill(true); } catch { }
            return null;
        }
        return ms.ToArray();
    }

    private async Task UpdateFallbackFrameAsync()
    {
        if (!_isVideo || _player != null) return;
        string? ffmpeg = FfmpegManager.GetFfmpegPath();
        if (ffmpeg == null) return;
        var bytes = await RunToBytesAsync(ffmpeg, new[]
        {
            "-hide_banner", "-nostdin", "-ss", _playhead.ToString("0.###", CultureInfo.InvariantCulture), "-i", _file,
            "-frames:v", "1", "-vf", "scale=-2:480", "-f", "image2pipe", "-c:v", "mjpeg", "-q:v", "4", "pipe:1"
        });
        var bmp = ToBitmap(bytes);
        if (bmp != null) _fallbackFrame.Source = bmp;
    }

    // ------------------------------------------------------------------ playback

    private void TogglePlay(bool selectionOnly)
    {
        if (_duration <= 0) return;
        if (_player == null)
        {
            if (!VlcManager.IsAvailable && FfmpegSetupWindow.EnsureVlc("برای پخش زنده در پنجرهٔ برش، VLC لازم است؛ خود برش بدون آن هم کار می‌کند.")) { InitPlayer(); return; }
            _status.Text = "پخش زنده در دسترس نیست؛ پیش‌نمایش با تصویر ثابت.";
            return;
        }

        if (_player.IsPlaying)
        {
            _player.SetPause(true);
            SetPlayingUi(false);
            return;
        }

        _playSelectionOnly = selectionOnly;
        if (selectionOnly || _playhead < _start || _playhead >= _end - 0.05) Seek(_start, force: true);
        if (_player.State is VLCState.Ended or VLCState.Stopped)
        {
            _player.Play(_media!);
            Seek(_playhead, force: true);
        }
        else _player.SetPause(false);
        SetPlayingUi(true);
    }

    private void SetPlayingUi(bool playing) => _playButton.Content = playing ? "⏸ توقف" : "▶ پخش";

    private void OnPlayerTime(double seconds)
    {
        if (_drag is DragTarget.Start or DragTarget.End or DragTarget.Range) return;
        _playhead = Math.Clamp(seconds, 0, _duration);
        if (_playSelectionOnly && _player?.IsPlaying == true && _playhead >= _end)
        {
            _player.SetPause(true);
            SetPlayingUi(false);
            _playhead = _end;
        }
        UpdatePlayhead();
    }

    private void Seek(double seconds, bool force = false)
    {
        _playhead = Math.Clamp(seconds, 0, _duration);
        UpdatePlayhead();
        if (_player != null)
        {
            if (!force && (DateTime.UtcNow - _lastSeek).TotalMilliseconds < 70) return;
            _lastSeek = DateTime.UtcNow;
            try { _player.Time = (long)(_playhead * 1000); } catch { }
        }
        else if (_isVideo)
        {
            _frameTimer.Stop();
            _frameTimer.Start();
        }
    }

    // ------------------------------------------------------------------ timeline

    private double TimelineWidth => Math.Max(1, _timeline.ActualWidth);
    private double XOf(double t) => _duration <= 0 ? 0 : t / _duration * TimelineWidth;
    private double TimeOf(double x) => Math.Clamp(x / TimelineWidth * _duration, 0, _duration);

    private void LayoutTimeline()
    {
        double h = _timeline.ActualHeight > 0 ? _timeline.ActualHeight : _timeline.Height;
        double xs = XOf(_start), xe = XOf(_end);
        Place(_dimLeft, 0, 0, xs, h);
        Place(_dimRight, xe, 0, Math.Max(0, TimelineWidth - xe), h);
        Place(_selection, xs, 0, Math.Max(0, xe - xs), h);
        Place(_startHandle, Math.Max(0, xs - 6), 0, 12, h);
        Place(_endHandle, Math.Min(TimelineWidth - 12, xe - 6), 0, 12, h);
        UpdatePlayhead();
    }

    private static void Place(FrameworkElement e, double x, double y, double w, double h)
    {
        Canvas.SetLeft(e, x);
        Canvas.SetTop(e, y);
        e.Width = Math.Max(0, w);
        e.Height = Math.Max(0, h);
    }

    private void UpdatePlayhead()
    {
        double h = _timeline.ActualHeight > 0 ? _timeline.ActualHeight : _timeline.Height;
        Place(_playLine, Math.Clamp(XOf(_playhead) - 1, 0, TimelineWidth - 2), 0, 2, h);
        _timeText.Text = $"{ToolUi.FormatTime(_playhead)} / {ToolUi.FormatTime(_duration)}";
    }

    private void Timeline_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_duration <= 0) return;
        double x = e.GetPosition(_overlay).X;
        double xs = XOf(_start), xe = XOf(_end);
        if (Math.Abs(x - xs) <= 10 && Math.Abs(x - xs) <= Math.Abs(x - xe)) _drag = DragTarget.Start;
        else if (Math.Abs(x - xe) <= 10) _drag = DragTarget.End;
        else if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) && x > xs && x < xe) { _drag = DragTarget.Range; _dragOffset = TimeOf(x) - _start; }
        else { _drag = DragTarget.Playhead; Seek(TimeOf(x), force: true); }
        _overlay.CaptureMouse();
        e.Handled = true;
    }

    private void Timeline_MouseMove(object sender, MouseEventArgs e)
    {
        double x = e.GetPosition(_overlay).X;
        if (_drag == DragTarget.None)
        {
            double xs = XOf(_start), xe = XOf(_end);
            _overlay.Cursor = Math.Abs(x - xs) <= 10 || Math.Abs(x - xe) <= 10 ? Cursors.SizeWE : Cursors.IBeam;
            return;
        }
        double t = TimeOf(x);
        switch (_drag)
        {
            case DragTarget.Start: SetStart(t); Seek(_start); break;
            case DragTarget.End: SetEnd(t); Seek(_end); break;
            case DragTarget.Playhead: Seek(t); break;
            case DragTarget.Range:
            {
                double len = _end - _start;
                double ns = Math.Clamp(t - _dragOffset, 0, _duration - len);
                _start = ns;
                _end = ns + len;
                UpdateFields();
                LayoutTimeline();
                Seek(_start);
                break;
            }
        }
    }

    private void Timeline_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_drag is DragTarget.Start or DragTarget.End or DragTarget.Playhead or DragTarget.Range)
            Seek(_drag == DragTarget.End ? _end : _drag == DragTarget.Start ? _start : _playhead, force: true);
        _drag = DragTarget.None;
        _overlay.ReleaseMouseCapture();
    }

    private void SetStart(double t)
    {
        _start = Math.Clamp(t, 0, Math.Max(0, _end - 0.1));
        UpdateFields();
        LayoutTimeline();
    }

    private void SetEnd(double t)
    {
        _end = Math.Clamp(t, Math.Min(_duration, _start + 0.1), _duration);
        UpdateFields();
        LayoutTimeline();
    }

    private void CommitBox(TextBox box, bool isStart)
    {
        if (ToolUi.TryParseTime(box.Text, out double t))
        {
            if (isStart) SetStart(t); else SetEnd(t);
            Seek(isStart ? _start : _end, force: true);
        }
        else UpdateFields();
    }

    private void UpdateFields()
    {
        _startBox.Text = ToolUi.FormatTime(_start);
        _endBox.Text = ToolUi.FormatTime(_end);
        UpdateLength();
    }

    private void UpdateLength()
    {
        double len = _removeSel.IsChecked == true ? _duration - (_end - _start) : _end - _start;
        _lengthText.Text = ToolUi.FormatTime(Math.Max(0, len));
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is TextBox || _duration <= 0) return;
        double step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 0.1 : 1.0;
        switch (e.Key)
        {
            case Key.Space: TogglePlay(selectionOnly: false); break;
            case Key.I: SetStart(_playhead); break;
            case Key.O: SetEnd(_playhead); break;
            // the timeline is left-to-right even in the RTL window
            case Key.Left: Seek(_playhead - step, force: true); break;
            case Key.Right: Seek(_playhead + step, force: true); break;
            case Key.Home: Seek(_start, force: true); break;
            case Key.End: Seek(_end, force: true); break;
            default: return;
        }
        e.Handled = true;
    }

    // ------------------------------------------------------------------ save

    private async Task SaveAsync()
    {
        if (_busy)
        {
            _cts?.Cancel();
            return;
        }
        if (_duration <= 0) return;
        if (_removeSel.IsChecked == true && _start <= 0.05 && _end >= _duration - 0.05)
        {
            _status.Foreground = ToolUi.Danger;
            _status.Text = "کل فایل انتخاب شده است؛ چیزی برای نگه‌داشتن نمی‌ماند.";
            return;
        }

        _player?.SetPause(true);
        SetPlayingUi(false);
        _busy = true;
        _cts = new CancellationTokenSource();
        _save.Content = "لغو";
        _reveal.Visibility = Visibility.Collapsed;
        _progress.Visibility = Visibility.Visible;
        _progress.Value = 0;
        _status.Foreground = ToolUi.Muted;
        _status.Text = "در حال برش…";

        var req = new TrimRequest(_start, _end, Precise: _precise.IsChecked == true,
            RemoveSelection: _removeSel.IsChecked == true, FadeAudio: _fade.IsChecked == true && _streams.HasAudio);
        var progress = new Progress<double>(f =>
        {
            _progress.Value = f;
            _status.Text = $"در حال برش… {(int)Math.Round(f * 100)}٪";
        });
        var result = await ConverterService.TrimAsync(_file, req, _streams, progress, _cts.Token);

        _busy = false;
        _save.Content = "✂ برش و ذخیره";
        _progress.Value = result.Success ? 1 : 0;
        _status.Foreground = result.Success ? ToolUi.Success : ToolUi.Danger;
        _status.Text = (result.Success ? "✓ " : string.Empty) + result.Message;
        if (result.Success)
        {
            _lastOutput = result.Outputs.FirstOrDefault();
            _reveal.Visibility = Visibility.Visible;
            Notifier.Show(result.Message, _lastOutput);
        }
    }

    private void Cleanup()
    {
        _cts?.Cancel();
        _frameTimer.Stop();
        var player = _player;
        var media = _media;
        var vlc = _vlc;
        _player = null;
        // LibVLC must not be stopped on its own event thread; dispose off the UI thread.
        Task.Run(() =>
        {
            try { player?.Stop(); } catch { }
            try { player?.Dispose(); } catch { }
            try { media?.Dispose(); } catch { }
            try { vlc?.Dispose(); } catch { }
        });
    }
}
