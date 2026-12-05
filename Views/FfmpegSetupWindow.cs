using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Shamsa.Services;

namespace Shamsa.Views;

/// <summary>
/// Shown when the FFmpeg engine is missing (portable copy, damaged install or a deleted folder):
/// on launch and before any action that needs it. Installs the engine with one click,
/// or copies a user-chosen ffmpeg.exe (with its DLLs) into the app's data folder.
/// </summary>
public sealed class FfmpegSetupWindow : Window
{
    private static FfmpegSetupWindow? _open;

    private readonly TextBlock _status;
    private readonly ProgressBar _bar;
    private readonly Button _install;
    private readonly Button _pick;
    private readonly Button _later;
    private CancellationTokenSource? _cts;
    private bool _busy;

    public bool Installed { get; private set; }

    private FfmpegSetupWindow(string? reason)
    {
        ToolUi.Style(this);
        Title = "نگارخانه — موتور FFmpeg";
        Width = 520;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Topmost = true;
        ShowInTaskbar = true;

        var root = new StackPanel { Margin = new Thickness(22) };

        var header = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
        header.Children.Add(new Border
        {
            Width = 46, Height = 46, CornerRadius = new CornerRadius(23),
            Background = ToolUi.Frozen("#33F43F5E"), BorderBrush = ToolUi.Danger, BorderThickness = new Thickness(1.5),
            Child = new TextBlock { Text = "!", FontSize = 24, FontWeight = FontWeights.Bold, Foreground = ToolUi.Danger,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
        });
        var titles = new StackPanel { Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        titles.Children.Add(ToolUi.Label("موتور FFmpeg نصب نیست", 18, ToolUi.Text, FontWeights.Bold));
        titles.Children.Add(ToolUi.Label("بخش ضروری نگارخانه برای کار با ویدیو، صدا و عکس", 12, ToolUi.Muted));
        header.Children.Add(titles);
        root.Children.Add(header);

        string body = (string.IsNullOrWhiteSpace(reason) ? string.Empty : reason + "\n\n") +
            "بدون FFmpeg این بخش‌ها کار نمی‌کنند: تبدیل فرمت، کم‌حجم‌سازی ویدیو و عکس و صدا، برش ویدیو و صوت، " +
            "ضبط صفحه و ساخت GIF. نصب خودکار حدود ۱۲۰ مگابایت دانلود دارد و فقط یک بار انجام می‌شود.";
        root.Children.Add(ToolUi.Card(ToolUi.Label(body, 13, ToolUi.Text)));

        _status = ToolUi.Label(string.Empty, 12, ToolUi.Muted);
        _status.Margin = new Thickness(2, 12, 0, 6);
        _bar = ToolUi.Progress();
        _bar.IsIndeterminate = false;
        _bar.Visibility = Visibility.Collapsed;
        root.Children.Add(_status);
        root.Children.Add(_bar);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 16, 0, 0) };
        _install = ToolUi.Button("نصب خودکار", primary: true, (_, _) => _ = InstallAsync());
        _pick = ToolUi.Button("انتخاب ffmpeg.exe…", onClick: (_, _) => PickManual());
        _later = ToolUi.Button("بعداً", onClick: (_, _) => CancelOrClose());
        _install.Margin = new Thickness(0);
        buttons.Children.Add(_install);
        buttons.Children.Add(_pick);
        buttons.Children.Add(_later);
        root.Children.Add(buttons);

        Content = root;
        Closing += (_, e) =>
        {
            if (_busy) { e.Cancel = true; _cts?.Cancel(); }
        };
        Closed += (_, _) => { if (ReferenceEquals(_open, this)) _open = null; };
    }

    /// <summary>Called once after launch: warns (non-blocking) when the engine is missing.</summary>
    public static void ShowStartupCheckIfMissing()
    {
        if (FfmpegManager.GetFfmpegPath(refresh: true) != null) return;
        AppLog.Warn("FFmpeg missing at startup; showing setup window.");
        ShowWindow(null, modal: false);
    }

    /// <summary>
    /// Returns true when FFmpeg is ready; otherwise asks the user to install it (modal) and returns the outcome.
    /// </summary>
    public static bool EnsureAvailable(string? reason = null)
    {
        if (FfmpegManager.GetFfmpegPath(refresh: true) != null) return true;
        var w = ShowWindow(reason ?? "این کار به موتور FFmpeg نیاز دارد.", modal: true);
        return w?.Installed == true || FfmpegManager.GetFfmpegPath(refresh: true) != null;
    }

    private static FfmpegSetupWindow? ShowWindow(string? reason, bool modal)
    {
        if (_open != null)
        {
            _open.Activate();
            return _open;
        }

        var w = _open = new FfmpegSetupWindow(reason);
        if (modal) w.ShowDialog();
        else w.Show();
        return w;
    }

    private async Task InstallAsync()
    {
        if (_busy) return;
        _busy = true;
        _cts = new CancellationTokenSource();
        _install.IsEnabled = false;
        _pick.IsEnabled = false;
        _later.Content = "لغو";
        _bar.Visibility = Visibility.Visible;
        _bar.IsIndeterminate = true;
        _status.Foreground = ToolUi.Muted;

        var progress = new Progress<string>(msg =>
        {
            _status.Text = msg;
            var m = System.Text.RegularExpressions.Regex.Match(msg, @"(\d{1,3})٪");
            if (m.Success && int.TryParse(m.Groups[1].Value, out int pct))
            {
                _bar.IsIndeterminate = false;
                _bar.Value = pct / 100.0;
            }
        });

        var (ok, message) = await FfmpegManager.DownloadFfmpegAsync(progress, _cts.Token);
        _busy = false;
        _bar.IsIndeterminate = false;
        _later.Content = ok ? "بستن" : "بعداً";
        _status.Text = message;

        if (ok && FfmpegManager.GetFfmpegPath(refresh: true) != null)
        {
            Installed = true;
            _bar.Value = 1;
            _status.Foreground = ToolUi.Success;
            _status.Text = "✓ FFmpeg نصب شد و آماده است.";
            Notifier.Show("موتور FFmpeg نصب شد؛ تبدیل، کم‌حجم‌سازی، برش و ضبط آماده‌اند.");
            await Task.Delay(1100);
            if (IsLoaded) Finish(true);
            return;
        }

        _status.Foreground = ToolUi.Danger;
        _install.IsEnabled = true;
        _install.Content = "تلاش دوباره";
        _pick.IsEnabled = true;
    }

    private void PickManual()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "انتخاب ffmpeg.exe",
            Filter = "FFmpeg (ffmpeg.exe)|ffmpeg.exe|برنامه (*.exe)|*.exe",
            CheckFileExists = true
        };
        if (dialog.ShowDialog(this) != true) return;

        try
        {
            string srcDir = Path.GetDirectoryName(dialog.FileName)!;
            string dest = Path.Combine(AppPaths.DataDir, "ffmpeg");
            Directory.CreateDirectory(dest);
            // Shared builds need their DLLs next to the exe, so copy the whole bin folder's binaries.
            foreach (var file in Directory.EnumerateFiles(srcDir).Where(f => f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
                         || Path.GetFileName(f).Equals("ffprobe.exe", StringComparison.OrdinalIgnoreCase)))
                File.Copy(file, Path.Combine(dest, Path.GetFileName(file)), overwrite: true);
            File.Copy(dialog.FileName, Path.Combine(dest, "ffmpeg.exe"), overwrite: true);

            if (FfmpegManager.GetFfmpegPath(refresh: true) != null)
            {
                Installed = true;
                Notifier.Show("FFmpeg انتخاب‌شده ثبت شد.");
                Finish(true);
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("Manual FFmpeg copy failed: " + ex.Message);
            _status.Foreground = ToolUi.Danger;
            _status.Text = "کپی FFmpeg ممکن نشد: " + ex.Message;
        }
    }

    private void CancelOrClose()
    {
        if (_busy) { _cts?.Cancel(); return; }
        Finish(Installed);
    }

    /// <summary>Closes the window; a modal one closes by setting DialogResult (Close() afterwards would throw).</summary>
    private void Finish(bool result)
    {
        try
        {
            DialogResult = result;
            return;
        }
        catch (InvalidOperationException) { /* shown modeless */ }
        Close();
    }
}
