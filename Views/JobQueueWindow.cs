using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Shamsa.Services;

namespace Shamsa.Views;

/// <summary>Media job queue: progress and time left per job, cancel, retry failed files, open the output folder.</summary>
public sealed class JobQueueWindow : Window
{
    private static JobQueueWindow? _instance;
    private readonly StackPanel _list = new();
    private readonly TextBlock _summary = ToolUi.Label(string.Empty, 13, ToolUi.Muted);
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private readonly Dictionary<int, (ProgressBar Bar, TextBlock Status, int StateKey)> _cards = new();
    private bool _dirty = true;

    public static void ShowQueue()
    {
        if (_instance == null)
        {
            _instance = new JobQueueWindow();
            _instance.Closed += (_, _) => _instance = null;
            _instance.Show();
        }
        else
        {
            if (_instance.WindowState == WindowState.Minimized) _instance.WindowState = WindowState.Normal;
            _instance.Activate();
        }
    }

    private JobQueueWindow()
    {
        Title = "صف کارهای رسانه — نگارخانه";
        Width = 560;
        Height = 560;
        MinWidth = 440;
        MinHeight = 320;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ToolUi.Style(this);

        var root = new DockPanel { Margin = new Thickness(18) };
        var header = new StackPanel();
        header.Children.Add(ToolUi.Label("صف کارها", 18, ToolUi.Gold, FontWeights.Bold));
        _summary.Margin = new Thickness(0, 4, 0, 10);
        header.Children.Add(_summary);
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);

        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 12, 0, 0) };
        footer.Children.Add(ToolUi.Button("لغو همه", onClick: (_, _) => JobQueue.CancelAll()));
        footer.Children.Add(ToolUi.Button("پاک کردن تمام‌شده‌ها", onClick: (_, _) => JobQueue.ClearFinished()));
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);

        root.Children.Add(new ScrollViewer { Content = _list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Content = root;

        JobQueue.Changed += OnQueueChanged;
        _tick.Tick += (_, _) => Refresh();
        _tick.Start();
        Closed += (_, _) => { JobQueue.Changed -= OnQueueChanged; _tick.Stop(); };
        Refresh();
    }

    private void OnQueueChanged() => _dirty = true;

    private void Refresh()
    {
        var jobs = JobQueue.Jobs;
        int pending = jobs.Count(j => !j.IsFinished);
        _summary.Text = jobs.Count == 0
            ? "کاری در صف نیست. فایل‌ها را روی منوی دایره‌ای بکشید یا از منوی راست‌کلیک اکسپلورر «نگارخانه» را انتخاب کنید."
            : pending == 0 ? $"همهٔ {Fa(jobs.Count)} کار تمام شد." : $"{Fa(pending)} کار در جریان یا در انتظار";

        bool structureChanged = _dirty || jobs.Count != _cards.Count || jobs.Any(j => !_cards.TryGetValue(j.Id, out var c) || c.StateKey != (int)j.State);
        if (structureChanged)
        {
            _dirty = false;
            _list.Children.Clear();
            _cards.Clear();
            foreach (var job in jobs.OrderByDescending(j => j.State == JobState.Running).ThenByDescending(j => j.Id))
                _list.Children.Add(BuildCard(job));
        }
        foreach (var job in jobs)
        {
            if (!_cards.TryGetValue(job.Id, out var card)) continue;
            card.Bar.Value = job.Progress;
            card.Status.Text = StatusText(job);
        }
    }

    private Border BuildCard(MediaJob job)
    {
        var stack = new StackPanel();
        string files = job.Files.Count == 1 ? Path.GetFileName(job.Files[0]) : $"{Fa(job.Files.Count)} مورد";
        stack.Children.Add(ToolUi.Label($"{job.Label}", 14, ToolUi.Text, FontWeights.SemiBold));
        stack.Children.Add(ToolUi.Label(files, 12, ToolUi.Muted));
        var bar = ToolUi.Progress();
        bar.Margin = new Thickness(0, 8, 0, 6);
        bar.Value = job.Progress;
        bar.Foreground = job.State switch
        {
            JobState.Failed => ToolUi.Danger,
            JobState.Cancelled => ToolUi.Muted,
            JobState.Done => ToolUi.Success,
            _ => ToolUi.Accent
        };
        stack.Children.Add(bar);
        var status = ToolUi.Label(StatusText(job), 12, job.State == JobState.Failed ? ToolUi.Danger : ToolUi.Muted);
        stack.Children.Add(status);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0) };
        if (!job.IsFinished)
            actions.Children.Add(Small("لغو", (_, _) => job.Cancel()));
        if (job.CanRetry)
            actions.Children.Add(Small(job.Result?.Failed is { Count: > 0 } f && job.State == JobState.Done ? $"تلاش دوباره ({Fa(f.Count)} فایل)" : "تلاش دوباره",
                (_, _) => JobQueue.Retry(job)));
        string? first = job.Result?.Outputs.FirstOrDefault();
        if (first != null)
            actions.Children.Add(Small("نمایش در پوشه", (_, _) => ShellActions.RevealInExplorer(first)));
        if (actions.Children.Count > 0) stack.Children.Add(actions);

        _cards[job.Id] = (bar, status, (int)job.State);
        var cardBorder = ToolUi.Card(stack, new Thickness(14, 12, 14, 12));
        cardBorder.Margin = new Thickness(0, 0, 0, 10);
        return cardBorder;
    }

    private static Button Small(string text, RoutedEventHandler click)
    {
        var b = ToolUi.Button(text, onClick: click);
        b.Padding = new Thickness(12, 5, 12, 5);
        b.MinWidth = 0;
        b.Margin = new Thickness(0, 0, 8, 0);
        return b;
    }

    private static string StatusText(MediaJob job) => job.State switch
    {
        JobState.Queued => "در انتظار…",
        JobState.Running => RunningText(job),
        JobState.Cancelled => "لغو شد",
        _ => job.Result?.Message ?? string.Empty
    };

    private static string RunningText(MediaJob job)
    {
        string pct = Fa((int)Math.Round(job.Progress * 100)) + "٪";
        string which = job.FileCount > 1 ? $" · {Fa(Math.Min(job.FileIndex + 1, job.FileCount))} از {Fa(job.FileCount)}" : string.Empty;
        string left = job.Remaining is { } r ? " · " + FormatLeft(r) + " مانده" : string.Empty;
        return pct + which + left + (job.CurrentFile.Length > 0 ? " · " + job.CurrentFile : string.Empty);
    }

    private static string FormatLeft(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{Fa((int)t.TotalHours)} ساعت و {Fa(t.Minutes)} دقیقه"
        : t.TotalMinutes >= 1 ? $"{Fa((int)t.TotalMinutes)} دقیقه" : $"{Fa(Math.Max(1, (int)t.TotalSeconds))} ثانیه";

    private static string Fa(int n) => DocumentPreviewService.PersianNumber(n);
}
