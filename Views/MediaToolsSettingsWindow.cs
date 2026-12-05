using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Shamsa.Services;

namespace Shamsa.Views;

/// <summary>
/// Settings for the media tools: the user's compression presets (with import/export), watermark,
/// burned-in subtitle style, GPU encoding, the Explorer menu and the update mirror.
/// </summary>
public sealed class MediaToolsSettingsWindow : Window
{
    public const int TabPresets = 0, TabWatermark = 1, TabSubtitles = 2, TabSystem = 3;
    private static MediaToolsSettingsWindow? _instance;

    private readonly TabControl _tabs = new() { Background = ToolUi.Bg, BorderThickness = new Thickness(0) };
    private readonly List<CustomPreset> _presets;
    private readonly ListBox _presetList = new() { Background = ToolUi.Surface, Foreground = ToolUi.Text, BorderBrush = ToolUi.Border, MinHeight = 260 };
    private readonly StackPanel _editor = new();
    private CustomPreset? _editing;

    public static void ShowSettings(int tab = TabPresets)
    {
        if (_instance == null)
        {
            _instance = new MediaToolsSettingsWindow();
            _instance.Closed += (_, _) => _instance = null;
            _instance.Show();
        }
        else _instance.Activate();
        _instance._tabs.SelectedIndex = Math.Clamp(tab, 0, _instance._tabs.Items.Count - 1);
    }

    private MediaToolsSettingsWindow()
    {
        Title = "تنظیمات ابزارهای رسانه — نگارخانه";
        Width = 760;
        Height = 640;
        MinWidth = 620;
        MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ToolUi.Style(this);
        _presets = SettingsService.Current.CustomPresets.Select(p => p.Clone()).ToList();

        _tabs.Items.Add(Tab("پریست‌های من", BuildPresetsTab()));
        _tabs.Items.Add(Tab("واترمارک", BuildWatermarkTab()));
        _tabs.Items.Add(Tab("زیرنویس", BuildSubtitleTab()));
        _tabs.Items.Add(Tab("سیستم و به‌روزرسانی", BuildSystemTab()));
        var root = new Grid { Margin = new Thickness(12) };
        root.Children.Add(_tabs);
        Content = root;
    }

    private static TabItem Tab(string header, UIElement content) => new()
    {
        Header = new TextBlock { Text = header, Padding = new Thickness(10, 4, 10, 4), FontWeight = FontWeights.SemiBold },
        Content = new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(6, 12, 6, 6) }
    };

    // ------------------------------------------------------------------ presets

    private static readonly string[] KindNames = { "همه فایل‌ها", "ویدیو", "تصویر", "صدا" };
    private static readonly string[] ResolutionNames = { "ابعاد اصلی", "۱۹۲۰ پیکسل (1080p)", "۱۲۸۰ پیکسل (720p)", "۱۰۲۴ پیکسل", "۷۲۰ پیکسل", "۷۵٪", "۵۰٪", "۸۵۴ پیکسل (480p)", "۵۱۲ پیکسل", "۱۳۵۰ پیکسل", "۱۰۸۰ پیکسل" };
    private static readonly string[] AspectNames = { "حفظ کادر", "۹:۱۶ عمودی", "۴:۵", "۱:۱ مربع", "۱۶:۹ افقی" };
    private static readonly string[] ImageFormatNames = { "هوشمند", "WEBP", "JPG", "حفظ فرمت" };
    private static readonly string[] AudioFormatNames = { "MP3", "M4A (AAC)", "OPUS" };
    private static readonly int[] TargetMbValues = { 0, 8, 10, 15, 25, 50, 100, 200 };
    private static readonly int[] AudioKbpsValues = { 0, 48, 64, 96, 128, 160, 192, 256, 320 };

    private UIElement BuildPresetsTab()
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(220) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var left = new StackPanel();
        left.Children.Add(ToolUi.Label("پریست‌ها در زیرمنوی «کم‌حجم» منوی دایره‌ای نمایش داده می‌شوند.", 12, ToolUi.Muted));
        _presetList.Margin = new Thickness(0, 8, 0, 8);
        _presetList.SelectionChanged += (_, _) => Edit(_presetList.SelectedItem as ListBoxItem is { Tag: CustomPreset p } ? p : null);
        left.Children.Add(_presetList);
        var row1 = new WrapPanel();
        row1.Children.Add(Small("➕ جدید", (_, _) => AddPreset(new CustomPreset { Settings = SettingsService.Current.Compression.Clone() })));
        row1.Children.Add(Small("رونوشت", (_, _) => { if (_editing != null) { var c = _editing.Clone(); c.Id = Guid.NewGuid().ToString("N")[..8]; c.Name += " (۲)"; AddPreset(c); } }));
        row1.Children.Add(Small("حذف", (_, _) => DeletePreset()));
        row1.Children.Add(Small("ورود از فایل…", (_, _) => ImportPresets()));
        row1.Children.Add(Small("خروجی گرفتن…", (_, _) => ExportPresets()));
        left.Children.Add(row1);
        grid.Children.Add(left);

        Grid.SetColumn(_editor, 2);
        grid.Children.Add(_editor);
        RefreshPresetList(_presets.FirstOrDefault());
        return grid;
    }

    private void RefreshPresetList(CustomPreset? select)
    {
        _presetList.Items.Clear();
        foreach (var p in _presets)
        {
            var item = new ListBoxItem { Content = $"{p.Icon}  {p.Name}  ·  {KindNames[Math.Clamp(p.Kind, 0, 3)]}", Tag = p, Padding = new Thickness(8, 6, 8, 6) };
            _presetList.Items.Add(item);
            if (ReferenceEquals(p, select)) _presetList.SelectedItem = item;
        }
        if (select == null) Edit(null);
    }

    private void AddPreset(CustomPreset p)
    {
        _presets.Add(p);
        RefreshPresetList(p);
        SavePresets();
    }

    private void DeletePreset()
    {
        if (_editing == null) return;
        if (MessageBox.Show(this, $"پریست «{_editing.Name}» حذف شود؟", "حذف پریست", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        _presets.Remove(_editing);
        RefreshPresetList(_presets.FirstOrDefault());
        SavePresets();
    }

    private void Edit(CustomPreset? p)
    {
        _editing = p;
        _editor.Children.Clear();
        if (p == null)
        {
            _editor.Children.Add(ToolUi.Label("هنوز پریستی نساخته‌اید. «جدید» را بزنید؛ تنظیمات فعلی کم‌حجم‌سازی نقطهٔ شروع آن است.\n\n" +
                "مثال: «تلگرام کاری» با ۷۲۰p، H.265 و سقف ۲۰ مگابایت.", 13, ToolUi.Muted));
            return;
        }
        var s = p.Settings;
        var name = ToolUi.Input(p.Name);
        var icon = ToolUi.Input(p.Icon, 60);
        var kind = ToolUi.Combo(KindNames, p.Kind);
        var res = ToolUi.Combo(ResolutionNames, s.ResolutionMode);
        var aspect = ToolUi.Combo(AspectNames, s.AspectMode);
        var codec = ToolUi.Combo(new[] { "H.264 (سازگار با همه‌جا)", "H.265 (نصف حجم)" }, s.VideoCodec);
        var quality = new Slider { Minimum = 15, Maximum = 95, Value = s.QualityPercent, Width = 220, HorizontalAlignment = HorizontalAlignment.Left, IsSnapToTickEnabled = true, TickFrequency = 1 };
        var qualityText = ToolUi.Label($"{s.QualityPercent}٪", 12, ToolUi.Muted);
        quality.ValueChanged += (_, _) => qualityText.Text = $"{(int)quality.Value}٪";
        var target = ToolUi.Combo(TargetMbValues.Select(v => v == 0 ? "بدون سقف (کیفیت ثابت)" : $"حداکثر {v} مگابایت"), Math.Max(0, Array.IndexOf(TargetMbValues, s.TargetVideoSizeMb)));
        var imgFmt = ToolUi.Combo(ImageFormatNames, s.ImageFormatMode);
        var audFmt = ToolUi.Combo(AudioFormatNames, s.AudioFormatMode);
        var audKbps = ToolUi.Combo(AudioKbpsValues.Select(v => v == 0 ? "خودکار" : $"{v} kbps"), Math.Max(0, Array.IndexOf(AudioKbpsValues, s.AudioKbps)));
        var docLevel = ToolUi.Combo(new[] { "کیفیت چاپ", "متعادل", "حداکثر" }, s.DocumentLevel);

        _editor.Children.Add(ToolUi.Row("نام", name));
        _editor.Children.Add(ToolUi.Row("آیکون (ایموجی)", icon));
        _editor.Children.Add(ToolUi.Row("برای", kind));
        _editor.Children.Add(Header("ویدیو و تصویر"));
        _editor.Children.Add(ToolUi.Row("ابعاد (ضلع بزرگ)", res));
        _editor.Children.Add(ToolUi.Row("برش کادر", aspect));
        var q = new StackPanel { Orientation = Orientation.Horizontal };
        q.Children.Add(quality);
        qualityText.Margin = new Thickness(8, 0, 0, 0);
        q.Children.Add(qualityText);
        _editor.Children.Add(ToolUi.Row("کیفیت", q));
        _editor.Children.Add(ToolUi.Row("کدک ویدیو", codec));
        _editor.Children.Add(ToolUi.Row("سقف حجم ویدیو", target));
        _editor.Children.Add(ToolUi.Row("فرمت تصویر", imgFmt));
        _editor.Children.Add(Header("صدا و اسناد"));
        _editor.Children.Add(ToolUi.Row("فرمت صدا", audFmt));
        _editor.Children.Add(ToolUi.Row("بیت‌ریت صدا", audKbps));
        _editor.Children.Add(ToolUi.Row("PDF و آفیس", docLevel));

        var buttons = new WrapPanel { Margin = new Thickness(0, 14, 0, 0) };
        buttons.Children.Add(ToolUi.Button("ذخیره", primary: true, (_, _) =>
        {
            p.Name = string.IsNullOrWhiteSpace(name.Text) ? "پریست من" : name.Text.Trim();
            p.Icon = string.IsNullOrWhiteSpace(icon.Text) ? "⭐" : icon.Text.Trim();
            p.Kind = Math.Max(0, kind.SelectedIndex);
            s.ResolutionMode = Math.Max(0, res.SelectedIndex);
            s.AspectMode = Math.Max(0, aspect.SelectedIndex);
            s.QualityPercent = (int)quality.Value;
            s.VideoCodec = Math.Max(0, codec.SelectedIndex);
            s.TargetVideoSizeMb = TargetMbValues[Math.Max(0, target.SelectedIndex)];
            s.ImageFormatMode = Math.Max(0, imgFmt.SelectedIndex);
            s.AudioFormatMode = Math.Max(0, audFmt.SelectedIndex);
            s.AudioKbps = AudioKbpsValues[Math.Max(0, audKbps.SelectedIndex)];
            s.DocumentLevel = Math.Max(0, docLevel.SelectedIndex);
            s.Preset = 4;
            SavePresets();
            RefreshPresetList(p);
            Notifier.Show($"پریست «{p.Name}» ذخیره شد.");
        }));
        buttons.Children.Add(ToolUi.Button("پیش‌فرض «هوشمند» شود", onClick: (_, _) =>
        {
            SettingsService.Update(st => st.Compression = p.Settings.Clone());
            Notifier.Show($"گزینهٔ «هوشمند» کم‌حجم‌سازی حالا تنظیمات «{p.Name}» را به کار می‌برد.");
        }));
        _editor.Children.Add(buttons);
    }

    private void SavePresets() => SettingsService.Update(s => s.CustomPresets = _presets.Select(p => p.Clone()).ToList());

    private void ExportPresets()
    {
        if (_presets.Count == 0) { Notifier.Show("پریستی برای خروجی گرفتن نیست."); return; }
        var dlg = new SaveFileDialog { Filter = "پریست نگارخانه (*.negarpreset)|*.negarpreset", FileName = "Negarkhaneh-presets.negarpreset" };
        if (dlg.ShowDialog(this) != true) return;
        File.WriteAllText(dlg.FileName, PresetFile.Serialize(_presets));
        Notifier.Show($"{_presets.Count} پریست ذخیره شد.", dlg.FileName);
    }

    private void ImportPresets()
    {
        var dlg = new OpenFileDialog { Filter = "پریست نگارخانه (*.negarpreset)|*.negarpreset|JSON|*.json" };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            var imported = PresetFile.Deserialize(File.ReadAllText(dlg.FileName), _presets.Select(p => p.Id));
            _presets.AddRange(imported);
            SavePresets();
            RefreshPresetList(imported.FirstOrDefault());
            Notifier.Show($"{imported.Count} پریست وارد شد.");
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "این فایل پریست معتبر نیست: " + ex.Message, "ورود پریست", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    // ------------------------------------------------------------------ watermark

    private UIElement BuildWatermarkTab()
    {
        var s = SettingsService.Current;
        var panel = new StackPanel();
        panel.Children.Add(ToolUi.Label("گزینهٔ «واترمارک» در منوی ابزار بیشترِ ویدیو و تصویر از این تنظیمات استفاده می‌کند. متن با قلم وزیرمتن و درست (راست‌به‌چپ) نوشته می‌شود.", 12.5, ToolUi.Muted));
        var text = ToolUi.Input(s.WatermarkText);
        var logo = ToolUi.Input(s.WatermarkImagePath);
        logo.FlowDirection = FlowDirection.LeftToRight;
        var browse = Small("انتخاب…", (_, _) =>
        {
            var dlg = new OpenFileDialog { Filter = "تصویر (PNG شفاف پیشنهاد می‌شود)|*.png;*.webp;*.jpg;*.jpeg" };
            if (dlg.ShowDialog(this) == true) logo.Text = dlg.FileName;
        });
        var logoRow = new DockPanel();
        DockPanel.SetDock(browse, Dock.Left);
        logoRow.Children.Add(browse);
        logoRow.Children.Add(logo);
        var pos = ToolUi.Combo(new[] { "بالا چپ", "بالا راست", "پایین چپ", "پایین راست", "وسط" }, s.WatermarkPosition);
        var opacity = new Slider { Minimum = 10, Maximum = 100, Value = s.WatermarkOpacity, Width = 220, HorizontalAlignment = HorizontalAlignment.Left };
        var size = new Slider { Minimum = 4, Maximum = 50, Value = s.WatermarkSizePercent, Width = 220, HorizontalAlignment = HorizontalAlignment.Left };

        panel.Children.Add(ToolUi.Row("متن", text));
        panel.Children.Add(ToolUi.Row("لوگو", logoRow));
        panel.Children.Add(ToolUi.Row("جایگاه", pos));
        panel.Children.Add(ToolUi.Row("شفافیت", opacity));
        panel.Children.Add(ToolUi.Row("اندازه (٪ عرض)", size));
        var save = ToolUi.Button("ذخیره", primary: true, (_, _) =>
        {
            SettingsService.Update(st =>
            {
                st.WatermarkText = text.Text.Trim();
                st.WatermarkImagePath = logo.Text.Trim();
                st.WatermarkPosition = Math.Max(0, pos.SelectedIndex);
                st.WatermarkOpacity = (int)opacity.Value;
                st.WatermarkSizePercent = (int)size.Value;
            });
            Notifier.Show("تنظیمات واترمارک ذخیره شد.");
        });
        save.HorizontalAlignment = HorizontalAlignment.Left;
        save.Margin = new Thickness(0, 14, 0, 0);
        panel.Children.Add(save);
        return panel;
    }

    // ------------------------------------------------------------------ subtitles

    private static readonly (string Name, string Hex)[] SubtitleColors = { ("سفید", "#FFFFFF"), ("زرد", "#FFE15A"), ("فیروزه‌ای", "#5EEAD4"), ("خاکستری روشن", "#E2E8F0") };

    private UIElement BuildSubtitleTab()
    {
        var s = SettingsService.Current;
        var panel = new StackPanel();
        panel.Children.Add(ToolUi.Label("ویدیو و فایل SRT/ASS را با هم روی منوی دایره‌ای بکشید، یا زیرنویس هم‌نام را کنار ویدیو بگذارید (مثل film.srt یا film.fa.srt). " +
            "زیرنویس‌های فارسی با کدگذاری قدیمی ویندوز (1256) خودکار درست خوانده می‌شوند.", 12.5, ToolUi.Muted));
        var size = new Slider { Minimum = 12, Maximum = 48, Value = s.SubtitleFontSize, Width = 220, HorizontalAlignment = HorizontalAlignment.Left, IsSnapToTickEnabled = true, TickFrequency = 1 };
        var sizeText = ToolUi.Label(s.SubtitleFontSize.ToString(), 12, ToolUi.Muted);
        size.ValueChanged += (_, _) => sizeText.Text = ((int)size.Value).ToString();
        var sizeRow = new StackPanel { Orientation = Orientation.Horizontal };
        sizeRow.Children.Add(size);
        sizeText.Margin = new Thickness(8, 0, 0, 0);
        sizeRow.Children.Add(sizeText);
        int colorIndex = Math.Max(0, Array.FindIndex(SubtitleColors, c => c.Hex.Equals(s.SubtitleColorHex, StringComparison.OrdinalIgnoreCase)));
        var color = ToolUi.Combo(SubtitleColors.Select(c => c.Name), colorIndex);
        panel.Children.Add(ToolUi.Row("اندازهٔ قلم", sizeRow));
        panel.Children.Add(ToolUi.Row("رنگ", color));
        var save = ToolUi.Button("ذخیره", primary: true, (_, _) =>
        {
            SettingsService.Update(st =>
            {
                st.SubtitleFontSize = (int)size.Value;
                st.SubtitleColorHex = SubtitleColors[Math.Max(0, color.SelectedIndex)].Hex;
            });
            Notifier.Show("تنظیمات زیرنویس ذخیره شد.");
        });
        save.HorizontalAlignment = HorizontalAlignment.Left;
        save.Margin = new Thickness(0, 14, 0, 0);
        panel.Children.Add(save);
        return panel;
    }

    // ------------------------------------------------------------------ system

    private UIElement BuildSystemTab()
    {
        var s = SettingsService.Current;
        var panel = new StackPanel();

        panel.Children.Add(Header("کارت گرافیک"));
        var hw = ToolUi.Check("رمزگذاری ویدیو با کارت گرافیک (NVIDIA NVENC، Intel Quick Sync، AMD AMF) — چند برابر سریع‌تر؛ اگر خطا بدهد خودکار با پردازنده انجام می‌شود", s.HardwareEncoding);
        hw.Checked += (_, _) => SettingsService.Update(st => st.HardwareEncoding = true);
        hw.Unchecked += (_, _) => SettingsService.Update(st => st.HardwareEncoding = false);
        panel.Children.Add(hw);
        var gpuStatus = ToolUi.Label(HardwareEncoders.Available.Count > 0 ? "در دسترس: " + string.Join("، ", HardwareEncoders.Available) : "هنوز بررسی نشده است.", 12, ToolUi.Muted);
        var probe = Small("بررسی کارت گرافیک", async (_, _) =>
        {
            string? ff = FfmpegManager.GetFfmpegPath();
            if (ff == null) { gpuStatus.Text = "FFmpeg پیدا نشد."; return; }
            gpuStatus.Text = "در حال آزمایش…";
            await HardwareEncoders.EnsureProbedAsync(ff);
            gpuStatus.Text = HardwareEncoders.Available.Count > 0
                ? "در دسترس: " + string.Join("، ", HardwareEncoders.Available)
                : "رمزگذار سخت‌افزاری پیدا نشد؛ پردازنده استفاده می‌شود.";
        });
        probe.HorizontalAlignment = HorizontalAlignment.Left;
        panel.Children.Add(probe);
        panel.Children.Add(gpuStatus);

        panel.Children.Add(Header("منوی راست‌کلیک اکسپلورر"));
        var explorer = ToolUi.Check("زیرمنوی «نگارخانه» روی ویدیو، صدا، تصویر و PDF (برش، کم‌حجم، تبدیل، اشتراک…)", s.ExplorerMenuEnabled);
        explorer.Checked += (_, _) => { SettingsService.Update(st => st.ExplorerMenuEnabled = true); ExplorerMenu.Sync(); };
        explorer.Unchecked += (_, _) => { SettingsService.Update(st => st.ExplorerMenuEnabled = false); ExplorerMenu.Sync(); };
        panel.Children.Add(explorer);
        panel.Children.Add(ToolUi.Label("در ویندوز ۱۱ زیر «Show more options» (یا Shift + کلیک راست) دیده می‌شود.", 12, ToolUi.Muted));

        panel.Children.Add(Header("تشخیص متن (OCR)"));
        panel.Children.Add(ToolUi.Label(OcrService.PersianAvailable ? "✓ موتور تشخیص متن فارسی ویندوز نصب است." : OcrService.PersianMissingMessage, 12.5,
            OcrService.PersianAvailable ? ToolUi.Success : ToolUi.Muted));

        panel.Children.Add(Header("آینهٔ به‌روزرسانی"));
        panel.Children.Add(ToolUi.Label("اگر گیت‌هاب در شبکهٔ شما کند یا مسدود است، آدرس HTTPS پوشه‌ای را بدهید که فایل‌های update.json، SHA256SUMS.txt و فایل‌های نصب یک انتشار در آن کپی شده‌اند. " +
            "فایل نصب همیشه با هش SHA-256 بررسی می‌شود و اگر برنامهٔ فعلی امضای دیجیتال داشته باشد، امضای نسخهٔ جدید هم باید با آن یکی باشد.", 12, ToolUi.Muted));
        var mirror = ToolUi.Input(s.UpdateMirrorUrl);
        mirror.FlowDirection = FlowDirection.LeftToRight;
        var mirrorStatus = ToolUi.Label(string.Empty, 12, ToolUi.Muted);
        var saveMirror = Small("ذخیرهٔ آینه", (_, _) =>
        {
            string url = mirror.Text.Trim();
            if (url.Length > 0 && !UpdateService.IsValidMirror(url)) { mirrorStatus.Text = "آدرس باید با https:// شروع شود."; mirrorStatus.Foreground = ToolUi.Danger; return; }
            SettingsService.Update(st => st.UpdateMirrorUrl = url.TrimEnd('/'));
            mirrorStatus.Text = url.Length == 0 ? "آینه حذف شد؛ فقط گیت‌هاب استفاده می‌شود." : "ذخیره شد.";
            mirrorStatus.Foreground = ToolUi.Success;
        });
        panel.Children.Add(ToolUi.Row("آدرس", mirror, 60));
        saveMirror.HorizontalAlignment = HorizontalAlignment.Left;
        panel.Children.Add(saveMirror);
        panel.Children.Add(mirrorStatus);
        return panel;
    }

    private static TextBlock Header(string text)
    {
        var t = ToolUi.Label(text, 14.5, ToolUi.Gold, FontWeights.Bold);
        t.Margin = new Thickness(0, 16, 0, 6);
        return t;
    }

    private static Button Small(string text, RoutedEventHandler click)
    {
        var b = ToolUi.Button(text, onClick: click);
        b.Padding = new Thickness(12, 6, 12, 6);
        b.MinWidth = 0;
        b.Margin = new Thickness(0, 0, 8, 8);
        return b;
    }
}

/// <summary>.negarpreset files: a versioned JSON list of compression presets.</summary>
public static class PresetFile
{
    private sealed record FileModel(int Version, List<CustomPreset> Presets);
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static string Serialize(IEnumerable<CustomPreset> presets) =>
        JsonSerializer.Serialize(new FileModel(1, presets.Select(p => p.Clone()).ToList()), Options);

    /// <summary>Validates and returns imported presets with fresh ids where they clash with <paramref name="existingIds"/>.</summary>
    public static List<CustomPreset> Deserialize(string json, IEnumerable<string> existingIds)
    {
        var model = JsonSerializer.Deserialize<FileModel>(json, Options) ?? throw new InvalidDataException("خالی");
        if (model.Presets == null || model.Presets.Count == 0) throw new InvalidDataException("پریستی در فایل نیست");
        if (model.Presets.Count > 100) throw new InvalidDataException("تعداد پریست‌ها بیش از حد است");
        var used = new HashSet<string>(existingIds, StringComparer.OrdinalIgnoreCase);
        var result = new List<CustomPreset>();
        foreach (var p in model.Presets)
        {
            if (p == null) continue;
            var s = p.Settings ?? new CompressionSettings();
            s.QualityPercent = Math.Clamp(s.QualityPercent, 15, 95);
            s.ResolutionMode = Math.Clamp(s.ResolutionMode, 0, 10);
            s.AspectMode = Math.Clamp(s.AspectMode, 0, 4);
            s.ImageFormatMode = Math.Clamp(s.ImageFormatMode, 0, 3);
            s.VideoCodec = Math.Clamp(s.VideoCodec, 0, 1);
            s.AudioFormatMode = Math.Clamp(s.AudioFormatMode, 0, 2);
            s.AudioKbps = Math.Clamp(s.AudioKbps, 0, 320);
            s.TargetVideoSizeMb = Math.Clamp(s.TargetVideoSizeMb, 0, 4000);
            s.DocumentLevel = Math.Clamp(s.DocumentLevel, 0, 2);
            string id = string.IsNullOrWhiteSpace(p.Id) || used.Contains(p.Id) || p.Id.Length > 32 || p.Id.Contains(':') ? Guid.NewGuid().ToString("N")[..8] : p.Id;
            used.Add(id);
            string name = string.IsNullOrWhiteSpace(p.Name) ? "پریست" : p.Name.Trim();
            result.Add(new CustomPreset
            {
                Id = id,
                Name = name.Length > 40 ? name[..40] : name,
                Icon = string.IsNullOrWhiteSpace(p.Icon) || p.Icon.Length > 8 ? "⭐" : p.Icon,
                Kind = Math.Clamp(p.Kind, 0, 3),
                Settings = s
            });
        }
        return result;
    }
}
