using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Shamsa.Services;

namespace Shamsa.Views;

/// <summary>
/// Workflows: what is to be done is ticked once, afterwards one click (or a file in the watched folder) does all of it.
/// Every change is saved at once.
/// </summary>
public sealed class WorkflowPage : UserControl
{
    private static WorkflowPage? _page;

    private readonly List<MediaWorkflow> _flows = MediaWorkflows.Current();
    private readonly ListBox _list = new() { Background = ToolUi.Surface, Foreground = ToolUi.Text, BorderBrush = ToolUi.Border, MinHeight = 180 };
    private readonly StackPanel _editor = new();
    private readonly TextBlock _title = ToolUi.Label("", 17, ToolUi.Text, FontWeights.Bold), _chain = ToolUi.Label("", 13, ToolUi.AccentHi), _status = ToolUi.Label("", 12.5, ToolUi.Muted);
    private readonly Button _run, _fix;
    private MediaWorkflow? _flow;
    private string[] _files = [];
    private bool _filling, _installing;

    /// <summary>The page inside the main window.</summary>
    public static FrameworkElement CreateHosted() => _page = new WorkflowPage();

    /// <summary>Opens the page; files that were chosen before wait for the run button.</summary>
    public static void Open(IReadOnlyList<string>? files = null, string? id = null)
    {
        if (MainHubWindow.Opener is not { } open) return;
        open("files.flows");
        _page?.Use(files ?? [], id);
    }

    internal WorkflowPage()
    {
        FlowDirection = FlowDirection.RightToLeft;
        AllowDrop = true;
        DragOver += (_, e) => { e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; };
        Drop += (_, e) => { if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } dropped) { e.Handled = true; Run(dropped); } };
        _run = ToolUi.Button("", primary: true, (_, _) => { if (_files.Length > 0) Run(_files); else PickAndRun(); });
        _run.Margin = new Thickness(0);
        _fix = ToolUi.Button("", onClick: (_, _) => Fix());

        var root = new StackPanel();
        var top = new StackPanel();
        top.Children.Add(_title);
        _chain.Margin = new Thickness(0, 6, 0, 10);
        top.Children.Add(_chain);
        var buttons = new WrapPanel();
        foreach (var b in new[] { _run, _fix, ToolUi.Button("📋 صف کارها", onClick: (_, _) => JobQueueWindow.ShowQueue()) }) buttons.Children.Add(b);
        top.Children.Add(buttons);
        _status.Margin = new Thickness(0, 10, 0, 0);
        top.Children.Add(_status);
        var card = ToolUi.Card(top, new Thickness(18, 14, 18, 14));
        card.Margin = new Thickness(0, 0, 0, 14);
        root.Children.Add(card);

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(220) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var left = new StackPanel();
        left.Children.Add(ToolUi.Label("در منوی دایره‌ای ← «ابزار بیشتر» ← «دستور کار» هم هستند.", 12, ToolUi.Muted));
        _list.Margin = new Thickness(0, 8, 0, 8);
        _list.SelectionChanged += (_, _) => { if (!_filling) Edit((_list.SelectedItem as ListBoxItem)?.Tag as MediaWorkflow); };
        left.Children.Add(_list);
        var row = new WrapPanel();
        row.Children.Add(Small("➕ جدید", () => Add(new MediaWorkflow())));
        row.Children.Add(Small("رونوشت", () =>
        {
            if (_flow == null) return;
            var copy = _flow.Clone();
            copy.Id = new MediaWorkflow().Id; copy.Name += " (۲)"; copy.Watch = false; // two workflows on one folder would do everything twice
            Add(copy);
        }));
        row.Children.Add(Small("حذف", Delete));
        left.Children.Add(row);
        grid.Children.Add(left);
        Grid.SetColumn(_editor, 2);
        grid.Children.Add(_editor);
        root.Children.Add(grid);
        Content = root;
        FillList();
        Edit(_flows.FirstOrDefault());
        IsVisibleChanged += (_, _) => { if (IsVisible) Reload(); };
    }

    /// <summary>The settings may have been restored or the watermark set while another page was open.</summary>
    private void Reload()
    {
        string? id = _flow?.Id;
        _flows.Clear();
        _flows.AddRange(MediaWorkflows.Current());
        Edit(_flows.FirstOrDefault(f => f.Id == id) ?? _flows.FirstOrDefault());
    }

    internal void Use(IReadOnlyList<string> files, string? id)
    {
        _files = files.ToArray();
        Edit(_flows.FirstOrDefault(f => f.Id == id) ?? _flows.FirstOrDefault(f => _files.Any(f.AppliesTo)) ?? _flow);
    }

    // ------------------------------------------------------------------ list

    private static Button Small(string text, Action click)
    {
        var b = ToolUi.Button(text, onClick: (_, _) => click());
        b.Padding = new Thickness(12, 5, 12, 5);
        b.MinWidth = 0;
        b.Margin = new Thickness(0, 0, 6, 6);
        return b;
    }

    private void FillList()
    {
        _filling = true;
        _list.Items.Clear();
        foreach (var f in _flows)
        {
            var item = new ListBoxItem { Content = $"{f.Icon}  {f.Name}" + (f.Watch ? "  👁" : ""), Tag = f, Padding = new Thickness(8, 6, 8, 6) };
            _list.Items.Add(item);
            if (ReferenceEquals(f, _flow)) _list.SelectedItem = item;
        }
        _filling = false;
    }

    private void Add(MediaWorkflow flow)
    {
        if (_flows.Count >= MediaWorkflows.Max) { Say($"بیشتر از {MediaWorkflows.Max.ToString().ToPersianDigits()} دستور کار نمی‌شود ساخت.", ToolUi.Gold); return; }
        _flows.Add(flow);
        Edit(flow);
        Save();
    }

    private void Delete()
    {
        if (_flow == null) return;
        if (MessageBox.Show($"«{_flow.Name}» حذف شود؟ فایل‌ها دست نمی‌خورند.", "دستور کار", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        int at = _flows.IndexOf(_flow);
        _flows.Remove(_flow);
        Edit(_flows.ElementAtOrDefault(Math.Min(at, _flows.Count - 1)));
        Save();
    }

    private void Save()
    {
        MediaWorkflows.Save(_flows);
        FillList();
        Refresh();
    }

    // ------------------------------------------------------------------ top card

    private void Say(string text, Brush color) { _status.Text = text; _status.Foreground = color; }

    private string? Problem => _flow == null ? null : MediaWorkflows.Problem(_flow, _files.Length > 0 ? _files : null);

    private void Refresh()
    {
        if (_flow == null)
        {
            _title.Text = "دستور کار خودکار";
            _chain.Text = "با «جدید» اولین دستور کار را بسازید.";
            _run.Visibility = _fix.Visibility = Visibility.Collapsed;
            Say("", ToolUi.Muted);
            return;
        }
        _title.Text = $"{_flow.Icon}  {_flow.Name}";
        var steps = _flow.Summary();
        _chain.Text = steps.Count == 0 ? "از پایین انتخاب کنید چه کارهایی انجام شود." : string.Join("  ←  ", steps);
        _run.Visibility = Visibility.Visible;
        int fitting = _files.Count(f => Directory.Exists(f) || _flow.AppliesTo(f));
        if (_files.Length > 0 && fitting == 0) _files = [];
        _run.Content = _files.Length > 0 ? $"▶ اجرا روی {fitting.ToString().ToPersianDigits()} فایل انتخاب‌شده" : "▶ انتخاب فایل و اجرا";
        string? problem = Problem;
        _run.IsEnabled = problem == null || (_files.Length == 0 && MediaWorkflows.NeedsSpeech(_flow) && MediaWorkflows.Problem(_flow, []) == null);
        string? fix = steps.Count == 0 || problem == null ? null
            : _flow.Watermark && !MediaActions.IsWatermarkConfigured ? "تنظیم واترمارک"
            : _flow.Cover == 3 && !File.Exists(_flow.CoverImage) ? "انتخاب عکس کاور"
            : MediaWorkflows.NeedsSpeech(_flow) ? "⬇ نصب بستهٔ فارسی (۵۱ مگابایت)" : null;
        _fix.Content = fix;
        _fix.Visibility = fix != null ? Visibility.Visible : Visibility.Collapsed;
        _fix.IsEnabled = !_installing;
        if (_installing) return;
        if (problem != null) Say(problem, ToolUi.Gold);
        else Say("فایل را روی همین صفحه هم می‌شود رها کرد. فایل اصلی دست نمی‌خورد و نتیجه کنارش ذخیره می‌شود.", ToolUi.Muted);
    }

    private async void Fix()
    {
        if (_flow == null) return;
        if (_flow.Watermark && !MediaActions.IsWatermarkConfigured) { MediaToolsSettingsWindow.ShowSettings(MediaToolsSettingsWindow.TabWatermark); return; }
        if (_flow.Cover == 3 && !File.Exists(_flow.CoverImage)) { PickCover(); return; }
        _installing = true;
        _fix.IsEnabled = false;
        Say("در حال دریافت بستهٔ فارسی…", ToolUi.Muted);
        string? error = null;
        try { await AutoSubtitle.InstallAsync(); }
        catch (Exception ex)
        {
            AppLog.Warn("Persian speech package: " + ex.Message);
            error = ex is System.Net.Http.HttpRequestException ? "بستهٔ فارسی دریافت نشد؛ اینترنت را بررسی کنید." : "بستهٔ فارسی نصب نشد: " + ex.Message;
        }
        _installing = false;
        Refresh();
        if (error != null) Say(error, ToolUi.Danger);
    }

    private void PickAndRun()
    {
        string all = string.Join(";", new[] { FileKind.Video, FileKind.Image, FileKind.Audio }.SelectMany(FileKinds.ExtensionsOf).Select(e => "*" + e));
        var open = new Microsoft.Win32.OpenFileDialog { Title = $"فایل‌ها برای «{_flow?.Name}»", Multiselect = true, Filter = "ویدیو، عکس و صدا|" + all };
        if (open.ShowDialog(Window.GetWindow(this)) == true) Run(open.FileNames);
    }

    private void Run(string[] files)
    {
        if (_flow == null) return;
        if (MediaActions.Start(_flow.Action, files) is not { } job) return;
        _files = [];
        Refresh();
        Say($"«{job.Label}» شروع شد؛ وقتی آماده شد خبر می‌دهیم.", ToolUi.Success);
    }

    // ------------------------------------------------------------------ editor

    private void Edit(MediaWorkflow? flow)
    {
        _flow = flow;
        FillList();
        _editor.Children.Clear();
        Refresh();
        if (flow == null) return;

        var icon = ToolUi.Input(flow.Icon, 52);
        icon.TextAlignment = TextAlignment.Center;
        icon.LostKeyboardFocus += (_, _) => Change(icon.Text.Trim() != flow.Icon, () => flow.Icon = icon.Text.Trim() is { Length: > 0 and <= 8 } t ? t : "⚙");
        System.Windows.Automation.AutomationProperties.SetName(icon, "شکلک دستور کار");
        var name = ToolUi.Input(flow.Name, 260);
        name.MaxLength = 40;
        name.Margin = new Thickness(8, 0, 0, 0);
        name.LostKeyboardFocus += (_, _) => Change(name.Text.Trim() != flow.Name && name.Text.Trim() != "", () => flow.Name = name.Text.Trim());
        System.Windows.Automation.AutomationProperties.SetName(name, "نام دستور کار");
        var names = new StackPanel { Orientation = Orientation.Horizontal };
        names.Children.Add(icon);
        names.Children.Add(name);

        Section("نام و خروجی",
            ToolUi.Row("نام", names),
            Choice("حجم و کیفیت نهایی", SizeNames(), SizeIds(), flow.Size, v => flow.Size = v));

        var film = new List<UIElement>
        {
            Choice("زیرنویس فارسی", ["ندارد", "خودکار، روی فیلم", "فقط فایل زیرنویس کنار فیلم"], ["0", "1", "2"], flow.Subtitle.ToString(), v => flow.Subtitle = int.Parse(v), rebuild: true)
        };
        if (flow.Subtitle == 1) film.Add(Choice("ظاهر زیرنویس", ["استاندارد", "درشت", "با کادر تیره", "بالای تصویر"], ["std", "big", "box", "top"], flow.SubtitleStyle, v => flow.SubtitleStyle = v));
        if (flow.Subtitle > 0) film.Add(Hint("تشخیص گفتار کامل نیست. اگر کنار فیلم زیرنویسی با همان نام باشد، همان استفاده می‌شود؛ پس متن را اصلاح کنید و دوباره اجرا کنید."));
        film.Add(Choice("کاور", ["ندارد", "بهترین فریم (خودکار)", "فریم یک ثانیهٔ مشخص", "عکس ثابت"], ["0", "1", "2", "3"], flow.Cover.ToString(), v => flow.Cover = int.Parse(v), rebuild: true));
        if (flow.Cover == 2)
        {
            var second = ToolUi.Input(ToolUi.FormatTime(flow.CoverSecond), 110);
            second.FlowDirection = FlowDirection.LeftToRight;
            second.HorizontalAlignment = HorizontalAlignment.Left;
            second.LostKeyboardFocus += (_, _) =>
            {
                if (ToolUi.TryParseTime(second.Text, out double t)) Change(Math.Abs(t - flow.CoverSecond) > 0.01, () => flow.CoverSecond = t);
                second.Text = ToolUi.FormatTime(flow.CoverSecond);
            };
            film.Add(ToolUi.Row("زمان فریم", second));
        }
        if (flow.Cover == 3)
        {
            var pick = new StackPanel { Orientation = Orientation.Horizontal };
            pick.Children.Add(Small("انتخاب عکس…", PickCover));
            var file = ToolUi.Label(flow.CoverImage == "" ? "" : Path.GetFileName(flow.CoverImage), 12.5, ToolUi.Muted);
            file.VerticalAlignment = VerticalAlignment.Center;
            pick.Children.Add(file);
            film.Add(ToolUi.Row("عکس کاور", pick));
        }
        if (flow.Cover > 0) film.Add(Tick("کاور، لحظهٔ اول فیلم هم باشد (پیام‌رسان‌ها همین را نشان می‌دهند)", flow.CoverFirstFrame, v => flow.CoverFirstFrame = v));
        film.Add(Tick("حذف صدای فیلم", flow.Mute, v => flow.Mute = v));
        Section("فیلم", film.ToArray());

        Section("فیلم و عکس",
            Choice("برش کادر", ["بدون برش", "۹:۱۶ عمودی (استوری)", "۴:۵ (پست)", "۱:۱ مربع", "۱۶:۹ افقی"], ["", "916", "45", "11", "169"], flow.Crop, v => flow.Crop = v),
            Tick("واترمارک (متن یا لوگوی تنظیم‌شده)", flow.Watermark, v => flow.Watermark = v),
            Tick("عکس: حذف مکان و اطلاعات دوربین", flow.StripInfo, v => flow.StripInfo = v));

        Section("سرعت و صدا",
            Choice("سرعت فیلم و صدا", ["عادی", "نصف (آهسته)", "۱٫۵ برابر", "۲ برابر (تند)"], ["", "0.5", "1.5", "2"], flow.Speed, v => flow.Speed = v),
            Tick("فایل صوتی: حذف سکوت دو سر و یکسان کردن بلندی", flow.CleanSound, v => flow.CleanSound = v));

        var folder = new StackPanel { Orientation = Orientation.Horizontal };
        folder.Children.Add(Small("انتخاب پوشه…", () =>
        {
            if (ShellActions.PickFolder(flow.WatchFolder, Window.GetWindow(this)) is not { } path) return;
            flow.WatchFolder = path;
            Save();
            Edit(flow);
        }));
        var where = ToolUi.Label(flow.WatchFolder == "" ? "هنوز انتخاب نشده" : FileKinds.Ltr(Path.GetFileName(flow.WatchFolder.TrimEnd('\\')) is { Length: > 0 } last ? last : flow.WatchFolder), 12.5, ToolUi.Muted);
        where.VerticalAlignment = VerticalAlignment.Center;
        where.TextTrimming = TextTrimming.CharacterEllipsis;
        where.TextWrapping = TextWrapping.NoWrap;
        where.MaxWidth = 340;
        where.ToolTip = flow.WatchFolder;
        folder.Children.Add(where);
        var watching = new List<UIElement>
        {
            Hint($"هر فایل تازه‌ای که در این پوشه بیفتد خودکار انجام می‌شود و نتیجه در پوشهٔ «{MediaWorkflows.ReadyFolder}» داخل همان می‌آید. فایل‌هایی که از قبل آنجا هستند دست نمی‌خورند."),
            ToolUi.Row("پوشه", folder),
            Tick("روشن باشد", flow.Watch, v => { flow.Watch = v; }, rebuild: true)
        };
        if (flow.Watch) watching.Add(MediaWorkflows.WatchProblem(flow) is { } trouble ? Hint("⚠ " + trouble, ToolUi.Gold) : Hint("✓ منتظر فایل تازه است.", ToolUi.Success));
        Section("پوشهٔ خودکار", watching.ToArray());
    }

    private void PickCover()
    {
        if (_flow is not { } flow) return;
        var open = new Microsoft.Win32.OpenFileDialog { Title = "عکس کاور", Filter = "عکس|*.jpg;*.jpeg;*.png;*.webp;*.bmp;*.tif;*.tiff;*.heic;*.avif" };
        if (open.ShowDialog(Window.GetWindow(this)) != true) return;
        flow.CoverImage = open.FileName;
        Save();
        Edit(flow);
    }

    private void Change(bool really, Action set, bool rebuild = false)
    {
        if (!really) return;
        set();
        Save();
        if (rebuild) Edit(_flow);
    }

    private static List<string> SizeIds() => [.. MediaWorkflows.Sizes, .. SettingsService.Current.CustomPresets.Select(p => "u." + p.Id)];

    private static List<string> SizeNames() =>
        [.. MediaWorkflows.Sizes.Select(id => id switch { "" => "بدون کم کردن حجم", "split" => "تقسیم به قسمت‌های زیر ۲۰ مگابایت (ایتا)", _ => ConverterService.PresetLabels[id] }),
         .. SettingsService.Current.CustomPresets.Select(p => $"{p.Icon} {p.Name}")];

    private FrameworkElement Choice(string label, IReadOnlyList<string> names, IReadOnlyList<string> values, string value, Action<string> set, bool rebuild = false)
    {
        int at = Math.Max(0, values.ToList().IndexOf(value));
        var box = ToolUi.Combo(names, at, 280);
        System.Windows.Automation.AutomationProperties.SetName(box, label);
        box.SelectionChanged += (_, _) => { if (box.SelectedIndex >= 0) Change(true, () => set(values[box.SelectedIndex]), rebuild); };
        return ToolUi.Row(label, box);
    }

    private FrameworkElement Tick(string text, bool value, Action<bool> set, bool rebuild = false)
    {
        var box = ToolUi.Check(text, value);
        box.Click += (_, _) => Change(true, () => set(box.IsChecked == true), rebuild);
        return box;
    }

    private static TextBlock Hint(string text, Brush? color = null)
    {
        var t = ToolUi.Label(text, 12, color ?? ToolUi.Muted);
        t.Margin = new Thickness(0, 2, 0, 6);
        return t;
    }

    private void Section(string title, params UIElement[] rows)
    {
        var body = new StackPanel();
        var head = ToolUi.Label(title, 14, ToolUi.Text, FontWeights.SemiBold);
        head.Margin = new Thickness(0, 0, 0, 6);
        body.Children.Add(head);
        foreach (var r in rows) body.Children.Add(r);
        var card = ToolUi.Card(body);
        card.Margin = new Thickness(0, 0, 0, 12);
        _editor.Children.Add(card);
    }
}
