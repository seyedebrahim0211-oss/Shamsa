using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NAudio.Wave;
using Shamsa.Services;

namespace Shamsa.Views;

/// <summary>
/// Persian subtitles for a video: listens to it on this PC, shows the lines so mistakes can be corrected
/// (unsure ones are golden, ▶ plays exactly that line), then saves an SRT or puts it on the film.
/// </summary>
public sealed class AutoSubtitleWindow : Window
{
    private readonly string _file;
    private readonly string _work = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "Negarkhaneh", "sub_" + Guid.NewGuid().ToString("N")[..10]);
    private readonly ObservableCollection<SubtitleCue> _cues = [];
    private readonly ListBox _list = new() { Background = ToolUi.Surface, Foreground = ToolUi.Text, BorderThickness = new Thickness(0), HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly Image _frame = new() { Stretch = Stretch.Uniform };
    private readonly TextBlock _onFrame = new() { Foreground = Brushes.White, FontSize = 17, FontWeight = FontWeights.Bold, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly Border _caption;
    private readonly TextBlock _info = ToolUi.Label("", 12.5, ToolUi.Muted), _status = ToolUi.Label("", 12.5, ToolUi.Muted);
    private readonly ProgressBar _progress = ToolUi.Progress();
    private readonly Button _start, _save, _burn, _soft;
    private string? _ffmpeg, _srt;
    private bool _busy, _dirty, _closed;
    private int _request;
    private CancellationTokenSource? _cts;
    private WaveOutEvent? _player;
    private Stream? _sound;

    public static void Open(string file)
    {
        try { var w = new AutoSubtitleWindow(file); w.Show(); w.Activate(); }
        catch (Exception ex)
        {
            AppLog.Error("Subtitle window failed to open", ex);
            Notifier.Show("باز کردن پنجرهٔ زیرنویس ممکن نشد: " + ex.Message);
        }
    }

    public static void Pick()
    {
        var open = new Microsoft.Win32.OpenFileDialog { Title = "ویدیویی که زیرنویس می‌خواهد", Filter = "ویدیو|" + string.Join(";", ExplorerMenu.VideoExtensions.Select(e => "*" + e)) };
        if (open.ShowDialog() == true) MediaActions.Start("autosub", new[] { open.FileName });
    }

    internal AutoSubtitleWindow(string file)
    {
        _file = file;
        ToolUi.Style(this);
        Title = "زیرنویس خودکار — " + System.IO.Path.GetFileName(file);
        Width = 820; Height = 800; MinWidth = 600; MinHeight = 560;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        _start = ToolUi.Button("🎙 ساخت زیرنویس", primary: true, (_, _) => _ = StartAsync());
        _save = ToolUi.Button("💾 ذخیرهٔ SRT", onClick: (_, _) => { if (Save() is { } srt) { Say("✓ ذخیره شد: " + System.IO.Path.GetFileName(srt), ToolUi.Success); ShellActions.RevealInExplorer(srt); } });
        _burn = ToolUi.Button("💬 نوشتن روی فیلم", onClick: (_, _) => PutOnFilm("subburn:std"));
        _burn.ToolTip = "برای ایتا، تلگرام و اینستاگرام: زیرنویس همیشه دیده می‌شود.";
        _soft = ToolUi.Button("🎚 زیرنویس جدا", onClick: (_, _) => PutOnFilm("subsoft"));
        _soft.ToolTip = "داخل فایل می‌رود و در پخش‌کننده خاموش و روشن می‌شود؛ تصویر دوباره ساخته نمی‌شود.";
        _caption = new Border { Background = ToolUi.Frozen("#A0000000"), CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 5, 12, 7), Margin = new Thickness(16), VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Center, Child = _onFrame, Visibility = Visibility.Collapsed };
        Content = BuildLayout();
        Enable();
        Loaded += async (_, _) => await InitializeAsync(startNow: true);
        PreviewKeyDown += (_, e) => { if (e.Key == Key.F5 && _list.SelectedItem is SubtitleCue c) { Play(c); e.Handled = true; } };
        Closing += (_, e) =>
        {
            if (_dirty && MessageBox.Show(this, "زیرنویس ذخیره نشده است. پنجره بسته شود؟", "زیرنویس خودکار", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) e.Cancel = true;
        };
        Closed += (_, _) =>
        {
            _closed = true;
            _cts?.Cancel();
            StopPlayer();
            if (!_busy) CleanUp();
        };
    }

    private void CleanUp() { try { if (Directory.Exists(_work)) Directory.Delete(_work, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } }
    private string Sound => System.IO.Path.Combine(_work, "sound.pcm");
    private void Say(string text, Brush color) { _status.Foreground = color; _status.Text = text; }

    private void Enable()
    {
        _save.IsEnabled = _burn.IsEnabled = _soft.IsEnabled = _cues.Count > 0 && !_busy;
        _start.IsEnabled = _ffmpeg != null;
        _start.Content = _busy ? "لغو" : !AutoSubtitle.Installed ? "⬇ نصب بستهٔ فارسی (۵۱ مگابایت)" : _cues.Count > 0 ? "🎙 از نو" : "🎙 ساخت زیرنویس";
    }

    private UIElement BuildLayout()
    {
        var root = new DockPanel { Margin = new Thickness(18) };
        var header = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        header.Children.Add(ToolUi.Label(System.IO.Path.GetFileName(_file), 16, ToolUi.Text, FontWeights.Bold));
        header.Children.Add(_info);
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);

        var picture = new Grid { Height = 230 };
        picture.Children.Add(_frame);
        picture.Children.Add(_caption);
        var frame = new Border { CornerRadius = new CornerRadius(12), BorderBrush = ToolUi.Border, BorderThickness = new Thickness(1), Background = ToolUi.Frozen("#FF050A14"), Child = picture };
        DockPanel.SetDock(frame, Dock.Top);
        root.Children.Add(frame);

        var footer = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        _progress.Visibility = Visibility.Collapsed;
        footer.Children.Add(_progress);
        _status.Margin = new Thickness(0, 4, 0, 6);
        footer.Children.Add(_status);
        var buttons = new WrapPanel();
        _start.Margin = new Thickness(0);
        foreach (var b in new[] { _start, _save, _burn, _soft }) buttons.Children.Add(b);
        footer.Children.Add(buttons);
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);

        _list.ItemsSource = _cues;
        _list.ItemTemplate = RowTemplate();
        _list.SetValue(VirtualizingPanel.IsVirtualizingProperty, true);
        _list.SetValue(VirtualizingPanel.ScrollUnitProperty, ScrollUnit.Pixel);
        _list.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled);
        _list.SelectionChanged += (_, _) => _ = ShowAsync();
        _list.AddHandler(System.Windows.Controls.Primitives.TextBoxBase.TextChangedEvent, new TextChangedEventHandler((s, e) =>
        {
            if (e.OriginalSource is TextBox { IsKeyboardFocusWithin: true } t) { _dirty = true; if (t.DataContext == _list.SelectedItem) Caption(t.Text); }
        }));
        root.Children.Add(new Border { Child = _list, CornerRadius = new CornerRadius(12), BorderBrush = ToolUi.Border, BorderThickness = new Thickness(1), Background = ToolUi.Surface, Padding = new Thickness(4), Margin = new Thickness(0, 12, 0, 0) });
        return root;
    }

    private sealed class TimeText : IValueConverter
    {
        public object Convert(object value, Type t, object p, CultureInfo c) => FileKinds.Ltr(ToolUi.FormatTime((double)value));
        public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
    }
    private sealed class SureBrush : IValueConverter
    {
        public object Convert(object value, Type t, object p, CultureInfo c) => (double)value < 0.75 ? ToolUi.Gold : ToolUi.Text;
        public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
    }

    private DataTemplate RowTemplate()
    {
        var row = new FrameworkElementFactory(typeof(DockPanel));
        row.SetValue(MarginProperty, new Thickness(2));
        FrameworkElementFactory Glyph(string text, string tip, Dock side, Action<SubtitleCue> click)
        {
            var b = new FrameworkElementFactory(typeof(TextBlock));
            b.SetValue(TextBlock.TextProperty, text);
            b.SetValue(TextBlock.ForegroundProperty, ToolUi.AccentHi);
            b.SetValue(TextBlock.BackgroundProperty, Brushes.Transparent);
            b.SetValue(TextBlock.PaddingProperty, new Thickness(9, 8, 9, 6));
            b.SetValue(CursorProperty, Cursors.Hand);
            b.SetValue(ToolTipProperty, tip);
            b.SetValue(System.Windows.Automation.AutomationProperties.NameProperty, tip);
            b.SetValue(DockPanel.DockProperty, side);
            b.AddHandler(MouseLeftButtonUpEvent, new MouseButtonEventHandler((s, _) => { if (((FrameworkElement)s).DataContext is SubtitleCue c) click(c); }));
            return b;
        }
        row.AppendChild(Glyph("▶", "شنیدن این خط (F5)", Dock.Left, c => { _list.SelectedItem = c; Play(c); }));
        row.AppendChild(Glyph("✕", "حذف این خط", Dock.Right, c => { if (_busy) return; _cues.Remove(c); _dirty = _cues.Count > 0; Enable(); }));
        var time = new FrameworkElementFactory(typeof(TextBlock));
        time.SetBinding(TextBlock.TextProperty, new Binding(nameof(SubtitleCue.Start)) { Converter = new TimeText(), Mode = BindingMode.OneTime });
        time.SetValue(TextBlock.ForegroundProperty, ToolUi.Muted);
        time.SetValue(TextBlock.FontSizeProperty, 11.5);
        time.SetValue(WidthProperty, 66.0);
        time.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        time.SetValue(DockPanel.DockProperty, Dock.Left);
        row.AppendChild(time);
        var text = new FrameworkElementFactory(typeof(TextBox));
        text.SetBinding(TextBox.TextProperty, new Binding(nameof(SubtitleCue.Text)) { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
        text.SetBinding(ForegroundProperty, new Binding(nameof(SubtitleCue.Confidence)) { Converter = new SureBrush(), Mode = BindingMode.OneTime });
        text.SetValue(BackgroundProperty, ToolUi.SurfaceHi);
        text.SetValue(BorderBrushProperty, ToolUi.Border);
        text.SetValue(TextBox.CaretBrushProperty, ToolUi.Text);
        text.SetValue(PaddingProperty, new Thickness(8, 5, 8, 5));
        text.SetValue(FontSizeProperty, 14.0);
        text.SetValue(TextBox.TextWrappingProperty, TextWrapping.Wrap);
        text.AddHandler(GotKeyboardFocusEvent, new KeyboardFocusChangedEventHandler((s, _) => _list.SelectedItem = ((FrameworkElement)s).DataContext));
        row.AppendChild(text);
        return new DataTemplate { VisualTree = row };
    }

    // ------------------------------------------------------------------ listening

    internal async Task InitializeAsync(bool startNow)
    {
        _ffmpeg = FfmpegManager.GetFfmpegPath(refresh: true);
        _info.Text = "گفتار فارسی روی همین رایانه و بدون اینترنت نوشته می‌شود. تشخیص کامل نیست: خط‌های طلایی مشکوک‌ترند؛ متن را همین‌جا اصلاح کنید.";
        Enable();
        if (_ffmpeg == null) { Say("FFmpeg نصب نیست.", ToolUi.Danger); return; }
        await ShowAsync();
        if (startNow && AutoSubtitle.Installed) await StartAsync();
    }

    internal async Task StartAsync()
    {
        if (_busy) { _cts?.Cancel(); return; }
        if (_ffmpeg == null) return;
        if (_dirty && MessageBox.Show(this, "از نو ساخته شود؟ اصلاح‌های ذخیره‌نشده پاک می‌شوند.", "زیرنویس خودکار", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        StopPlayer();
        _busy = true;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        Enable();
        _progress.Value = 0;
        _progress.Visibility = Visibility.Visible;
        try
        {
            if (!AutoSubtitle.Installed)
            {
                Say("در حال دریافت بستهٔ فارسی…", ToolUi.Muted);
                await AutoSubtitle.InstallAsync();
                ct.ThrowIfCancellationRequested();
            }
            Say("در حال جدا کردن صدا…", ToolUi.Muted);
            var streams = await FfmpegProbe.ProbeAsync(_ffmpeg, _file, ct);
            if (!streams.HasAudio) { Say("این ویدیو صدا ندارد.", ToolUi.Gold); return; }
            Directory.CreateDirectory(_work);
            var (ok, error) = await AutoSubtitle.ExtractAsync(_ffmpeg, _file, Sound, null, ct, streams.DurationSeconds);
            if (!ok) { Say("صدای ویدیو خوانده نشد: " + error, ToolUi.Danger); return; }
            IProgress<double> progress = new Progress<double>(f =>
            {
                if (!_busy) return;
                _progress.Value = f;
                _status.Text = $"در حال نوشتن گفتار… {((int)Math.Round(f * 100)).ToString().ToPersianDigits()}٪";
            });
            progress.Report(0);
            var cues = await Task.Run(() =>
            {
                using var pcm = File.OpenRead(Sound);
                return AutoSubtitle.BuildCues(AutoSubtitle.Listen(pcm, progress.Report, ct));
            }, ct);
            if (_closed) return;
            _busy = false;
            _cues.Clear();
            foreach (var c in cues) _cues.Add(c);
            _srt = null;
            _dirty = cues.Count > 0;
            if (cues.Count == 0) { Say("گفتار فارسی در این ویدیو شنیده نشد.", ToolUi.Gold); return; }
            int unsure = cues.Count(c => c.Confidence < 0.75);
            Say($"✓ {cues.Count.ToString().ToPersianDigits()} خط نوشته شد" + (unsure > 0 ? $"؛ {unsure.ToString().ToPersianDigits()} خط طلایی را بازبینی کنید." : "."), ToolUi.Success);
            _list.SelectedIndex = 0;
            if (!IsActive) Notifier.Show("زیرنویس آمادهٔ بازبینی است: " + System.IO.Path.GetFileName(_file));
        }
        catch (OperationCanceledException) { Say("لغو شد.", ToolUi.Muted); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Net.Http.HttpRequestException or DllNotFoundException)
        {
            AppLog.Warn("Subtitles: " + ex.Message);
            Say(ex is System.Net.Http.HttpRequestException ? "بستهٔ فارسی دریافت نشد؛ اینترنت را بررسی کنید." : "زیرنویس ساخته نشد: " + ex.Message, ToolUi.Danger);
        }
        finally
        {
            _busy = false;
            _progress.Visibility = Visibility.Collapsed;
            if (_closed) CleanUp(); else Enable();
        }
    }

    // ------------------------------------------------------------------ correcting

    private void Caption(string text)
    {
        _onFrame.Text = text;
        _caption.Visibility = string.IsNullOrWhiteSpace(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    internal async Task ShowAsync()
    {
        if (_ffmpeg == null || _closed) return;
        int mine = ++_request;
        var cue = _list.SelectedItem as SubtitleCue;
        Caption(cue?.Text ?? "");
        double at = cue != null ? (cue.Start + cue.End) / 2 : 0;
        var picture = MediaTrimWindow.ToBitmap(await MediaTrimWindow.RunToBytesAsync(_ffmpeg, new[]
        {
            "-hide_banner", "-nostdin", "-ss", at.ToString("0.###", CultureInfo.InvariantCulture), "-i", _file, "-map", "0:V:0", "-frames:v", "1", "-vf", "scale=-2:460", "-f", "image2pipe", "-c:v", "mjpeg", "-q:v", "4", "pipe:1"
        }));
        if (mine == _request && !_closed && picture != null) _frame.Source = picture;
    }

    private void StopPlayer()
    {
        _player?.Dispose();
        _player = null;
        _sound?.Dispose();
        _sound = null;
    }

    private void Play(SubtitleCue cue)
    {
        StopPlayer();
        if (_busy || !File.Exists(Sound)) return;
        try
        {
            const int second = AutoSubtitle.SampleRate * 2;
            byte[] part;
            using (var all = File.OpenRead(Sound))
            {
                long from = Math.Clamp((long)((cue.Start - 0.15) * AutoSubtitle.SampleRate) * 2, 0, all.Length), to = Math.Clamp((long)((cue.End + 0.15) * AutoSubtitle.SampleRate) * 2, from, all.Length);
                part = new byte[Math.Min(to - from, 60 * second)];
                all.Position = from;
                all.ReadExactly(part);
            }
            _sound = new RawSourceWaveStream(new MemoryStream(part), new WaveFormat(AutoSubtitle.SampleRate, 16, 1));
            _player = new WaveOutEvent();
            _player.Init((IWaveProvider)_sound);
            _player.Play();
        }
        catch (Exception ex) when (ex is NAudio.MmException or IOException or InvalidOperationException)
        {
            AppLog.Warn("Playing a subtitle line: " + ex.Message);
            Say("پخش صدا ممکن نشد: " + ex.Message, ToolUi.Danger);
        }
    }

    /// <summary>Beside the video under its name; a subtitle that was there before is never replaced.</summary>
    internal string? Save()
    {
        if (_cues.Count == 0) return null;
        try
        {
            _srt ??= ConverterService.GetUniquePath(System.IO.Path.ChangeExtension(_file, ".srt"));
            File.WriteAllText(_srt, AutoSubtitle.ToSrt(_cues), new System.Text.UTF8Encoding(true));
            _dirty = false;
            return _srt;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _srt = null;
            Say("زیرنویس ذخیره نشد: " + ex.Message, ToolUi.Danger);
            return null;
        }
    }

    internal void ShowCues(IEnumerable<SubtitleCue> cues) { _cues.Clear(); foreach (var c in cues) _cues.Add(c); _list.SelectedIndex = 0; Enable(); }

    private void PutOnFilm(string action)
    {
        if (Save() is not { } srt) return;
        JobQueue.Enqueue(action, new[] { _file, srt });
        Say("زیرنویس ذخیره شد و ساخت فیلم در صف کارها قرار گرفت؛ وقتی آماده شد خبر می‌دهیم.", ToolUi.Success);
    }
}
