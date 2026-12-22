using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using Shamsa.Desktop.Launcher;
using StudioUi = Shamsa.Desktop.Widgets.StudioUi;
using Shamsa.Services;

namespace Shamsa.Views;

/// <summary>The two cards of the «منوی دایره‌ای» page: the look of the ring and the user's own apps.</summary>
internal static class DonutSettingsCards
{
    private static Button Tile(FrameworkElement? picture, string title, bool selected, Action click)
    {
        var body = new StackPanel();
        if (picture != null) body.Children.Add(picture);
        body.Children.Add(new TextBlock { Text = title + (selected ? "  ✓" : ""), TextAlignment = TextAlignment.Center, Margin = new Thickness(0, picture == null ? 0 : 6, 0, 0), FontWeight = selected ? FontWeights.Bold : FontWeights.Normal });
        var b = new Button { Content = body, Margin = new Thickness(0, 0, 8, 8), Padding = new Thickness(picture == null ? 14 : 8, 7, picture == null ? 14 : 8, 7), BorderThickness = new Thickness(selected ? 2 : 1) };
        if (selected) b.SetResourceReference(Control.BorderBrushProperty, "AccentBrush");
        System.Windows.Automation.AutomationProperties.SetName(b, title);
        b.Click += (_, _) => click();
        return b;
    }

    private static FrameworkElement Slider(string label, double min, double max, double value, string unit, Action<int> set)
    {
        var text = new TextBlock { Width = 58, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0), Text = FileKinds.Ltr($"{value:0}{unit}") };
        var slider = new Slider { Minimum = min, Maximum = max, Value = value, Width = 240, TickFrequency = 5, IsSnapToTickEnabled = true, VerticalAlignment = VerticalAlignment.Center };
        System.Windows.Automation.AutomationProperties.SetName(slider, label);
        // Saving on every step of a drag would write the settings file dozens of times.
        var save = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        save.Tick += (_, _) => { save.Stop(); set((int)slider.Value); };
        slider.ValueChanged += (_, e) => { text.Text = FileKinds.Ltr($"{e.NewValue:0}{unit}"); save.Stop(); save.Start(); };
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left };
        row.Children.Add(slider);
        row.Children.Add(text);
        return (FrameworkElement)StudioUi.Labeled(label, row);
    }

    // ------------------------------------------------------------------ look

    public static FrameworkElement Look(Action? tryIt)
    {
        var root = new StackPanel();
        root.Children.Add(StudioUi.Title("شکل و جلوهٔ منو"));
        root.Children.Add(StudioUi.Muted("مدل‌های «مات»، «روشن»، «تیره» و «مایع» پشت منو را واقعاً محو می‌کنند. هر مدل با هر شکل و جلوه‌ای ترکیب می‌شود."));
        var styles = new WrapPanel();
        var shapes = new WrapPanel();
        var openings = new WrapPanel();
        var accents = new WrapPanel();

        void Fill()
        {
            var s = SettingsService.Current;
            void Set(Action<AppSettings> change) { SettingsService.Update(change); Fill(); }
            styles.Children.Clear(); shapes.Children.Clear(); openings.Children.Clear(); accents.Children.Clear();
            foreach (var st in DonutLook.Styles)
                styles.Children.Add(Tile(DonutLook.Preview(st.Id, DonutLook.Shape(s.DonutShape), s.DonutAccentHex), st.Name, DonutLook.Style(s.DonutStyle).Id == st.Id, () => Set(x => x.DonutStyle = st.Id)));
            foreach (var (id, name) in DonutLook.Shapes)
                shapes.Children.Add(Tile(DonutLook.Preview(s.DonutStyle, id, s.DonutAccentHex, 92), name, DonutLook.Shape(s.DonutShape) == id, () => Set(x => x.DonutShape = id)));
            foreach (var (id, name) in DonutLook.Openings)
                openings.Children.Add(Tile(null, name, DonutLook.Opening(s.DonutOpening) == id, () => Set(x => x.DonutOpening = id)));
            accents.Children.Add(Tile(null, "رنگ خود مدل", s.DonutAccentHex.Length == 0, () => Set(x => x.DonutAccentHex = "")));
            foreach (var hex in new[] { "#14B8A6", "#3B82F6", "#8B5CF6", "#EC4899", "#EF4444", "#F59E0B", "#22C55E" })
            {
                var dot = new Border { Width = 22, Height = 22, CornerRadius = new CornerRadius(11), Background = DonutLook.Solid(hex) };
                bool on = string.Equals(s.DonutAccentHex, hex, StringComparison.OrdinalIgnoreCase);
                var b = new Button { Content = dot, Padding = new Thickness(6), Margin = new Thickness(0, 0, 6, 8), BorderThickness = new Thickness(on ? 2 : 1), ToolTip = hex };
                if (on) b.SetResourceReference(Control.BorderBrushProperty, "GoldBrush");
                System.Windows.Automation.AutomationProperties.SetName(b, "رنگ " + hex);
                b.Click += (_, _) => Set(x => x.DonutAccentHex = hex);
                accents.Children.Add(b);
            }
            accents.Children.Add(Tile(null, "رنگ دلخواه…", false, () =>
            {
                if (InputDialog.Ask("رنگ منو", "کد رنگ را بنویس؛ مثلاً ‎#FF8800", s.DonutAccentHex) is not { } text) return;
                if (!text.StartsWith('#')) text = "#" + text;
                if (ThemeService.TryParseAccent(text, out _)) Set(x => x.DonutAccentHex = text);
                else Notifier.Show("کد رنگ درست نیست؛ شش رقم مثل ‎#FF8800 لازم است.");
            }));
        }
        Fill();

        root.Children.Add(styles);
        root.Children.Add(StudioUi.Title("شکل گزینه‌ها"));
        root.Children.Add(shapes);
        root.Children.Add(StudioUi.Title("جلوهٔ باز شدن"));
        root.Children.Add(openings);
        root.Children.Add(StudioUi.Title("رنگ برجسته"));
        root.Children.Add(accents);
        var now = SettingsService.Current;
        root.Children.Add(Slider("اندازهٔ منو", 80, 140, now.DonutSizePercent, "%", v => SettingsService.Update(s => s.DonutSizePercent = v)));
        root.Children.Add(Slider("پررنگی پس‌زمینه", 20, 100, now.DonutOpacityPercent, "%", v => SettingsService.Update(s => s.DonutOpacityPercent = v)));
        root.Children.Add(StudioUi.Toggle("نمایش صفحهٔ پشت گزینه‌ها (خاموش = گزینه‌های شناور)", now.DonutShowRing, v => SettingsService.Update(s => s.DonutShowRing = v), () => { }));
        root.Children.Add(StudioUi.Toggle("درخشش گزینهٔ زیر موس و حلقهٔ چرخان", now.DonutGlow, v => SettingsService.Update(s => s.DonutGlow = v), () => { }));
        if (tryIt != null)
        {
            var demo = StudioUi.Button("نمایش آزمایشی", tryIt, "AccentButton");
            demo.HorizontalAlignment = HorizontalAlignment.Left;
            root.Children.Add(demo);
        }
        return StudioUi.Card(root);
    }

    // ------------------------------------------------------------------ apps

    public static FrameworkElement Apps()
    {
        var root = new StackPanel();
        string shortcut = GlobalHotkeyService.FormatShortcut(SettingsService.Current.DonutShortcutModifiers, SettingsService.Current.DonutShortcutKey);
        root.Children.Add(StudioUi.Title("حلقهٔ برنامه‌ها"));
        root.Children.Add(StudioUi.Muted($"وقتی فایلی انتخاب نشده و زیر موس هم چیزی نیست، {FileKinds.Ltr(shortcut)} این برنامه‌ها را می‌آورد. در منو با چرخ موس یا Tab صفحه عوض می‌شود، عدد ۱ تا ۸ انتخاب می‌کند و راست‌کلیک همین صفحه را باز می‌کند. خود میانبر پایین همین صفحه عوض می‌شود."));
        root.Children.Add(StudioUi.Toggle("نمایش حلقهٔ برنامه‌ها وقتی فایلی انتخاب نیست", SettingsService.Current.QuickAppsEnabled, v => SettingsService.Update(s => s.QuickAppsEnabled = v), () => { }));

        var (editor, add) = Editor(QuickApps.Current, QuickApps.Save, QuickApps.MaxApps, () => QuickApps.Save(null));
        root.Children.Add(editor);
        root.Children.Add(StudioUi.Muted("برنامه، میانبر یا پوشه را می‌توانی مستقیم روی همین کارت هم بیندازی."));
        return Droppable(StudioUi.Card(root), add);
    }

    private static FrameworkElement Droppable(Border card, Action<IEnumerable<QuickApp>> add)
    {
        card.AllowDrop = true;
        card.DragOver += (_, e) => { e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Link | DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; };
        card.Drop += (_, e) =>
        {
            e.Handled = true;
            if (e.Data.GetData(DataFormats.FileDrop) is string[] paths) add(paths.Select(FromPath));
        };
        return card;
    }

    // ------------------------------------------------------------------ rings of single programs

    public static FrameworkElement Programs()
    {
        var root = new StackPanel();
        root.Children.Add(StudioUi.Title("حلقهٔ جدا برای هر برنامه"));
        root.Children.Add(StudioUi.Muted("وقتی یکی از این برنامه‌ها جلوی صفحه است، منو اول ابزارهای همان برنامه را نشان می‌دهد و با Shift یا چرخ موس به برنامه‌های خودت می‌رود. هر گزینه می‌تواند یک کلید میانبر باشد که در همان برنامه زده می‌شود، یا یک برنامه، پوشه یا سایت."));
        var tiles = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        var body = new StackPanel();
        root.Children.Add(tiles);
        root.Children.Add(body);
        int at = 0;
        Action<IEnumerable<QuickApp>> add = _ => { };

        void Change(Action<List<ProgramRing>> edit)
        {
            var rings = ProgramRings.Current().Select(r => r.Clone()).ToList();
            edit(rings);
            ProgramRings.Save(rings);
        }

        void Fill()
        {
            var rings = ProgramRings.Current();
            at = Math.Clamp(at, 0, Math.Max(0, rings.Count - 1));
            tiles.Children.Clear();
            body.Children.Clear();
            for (int i = 0; i < rings.Count; i++)
            {
                int index = i;
                var tile = Tile(null, rings[i].Name, i == at, () => { at = index; Fill(); });
                if (!rings[i].On) tile.Opacity = .55;
                tiles.Children.Add(tile);
            }
            var more = StudioUi.Button("＋ برنامهٔ تازه", () => { });
            more.Click += (_, _) => PickProgram(more, AddRing);
            tiles.Children.Add(more);
            if (rings.Count == 0) { add = _ => { }; return; }

            var ring = rings[at];
            int here = at;
            body.Children.Add(StudioUi.Toggle($"حلقهٔ «{ring.Name}» روشن باشد", ring.On, v => { Change(r => r[here].On = v); Fill(); }, () => { }));
            body.Children.Add(StudioUi.Muted("برای برنامهٔ: " + FileKinds.Ltr(ring.Process)));
            var (editor, adder) = Editor(() => ProgramRings.Current().ElementAtOrDefault(here)?.Items ?? [], items => Change(r => r[here].Items = items), QuickApps.PageSize, null);
            add = adder;
            body.Children.Add(editor);
            var remove = StudioUi.Button($"حذف حلقهٔ «{ring.Name}»", () =>
            {
                if (MessageBox.Show($"حلقهٔ «{ring.Name}» و گزینه‌هایش حذف شود؟", "نگارخانه", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
                Change(r => r.RemoveAt(here));
                Fill();
            }, "GhostButton");
            remove.HorizontalAlignment = HorizontalAlignment.Left;
            body.Children.Add(remove);
        }

        void AddRing(string process, string name)
        {
            var rings = ProgramRings.Current();
            int known = rings.FindIndex(r => r.Fits(process));
            if (known >= 0) { at = known; Fill(); return; }
            if (rings.Count >= ProgramRings.MaxRings) { Notifier.Show("تعداد حلقه‌ها به سقف رسیده است؛ یکی را حذف کن."); return; }
            Change(r => r.Add(new ProgramRing { Process = process, Name = name }));
            at = rings.Count;
            Fill();
        }

        Fill();
        var reset = StudioUi.Button("بازنشانی همهٔ حلقه‌ها", () =>
        {
            if (MessageBox.Show("حلقهٔ همهٔ برنامه‌ها به حالت اولیه برگردد؟ تغییرهای خودت پاک می‌شود.", "نگارخانه", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            ProgramRings.Save(null);
            at = 0;
            Fill();
        }, "GhostButton");
        reset.HorizontalAlignment = HorizontalAlignment.Left;
        root.Children.Add(reset);
        return Droppable(StudioUi.Card(root), items => add(items));
    }

    /// <summary>Programs with a window open right now, or any .exe.</summary>
    private static void PickProgram(Button near, Action<string, string> picked)
    {
        var menu = new ContextMenu { PlacementTarget = near, FlowDirection = FlowDirection.RightToLeft };
        var open = new SortedDictionary<string, string>(StringComparer.CurrentCultureIgnoreCase);
        foreach (var p in System.Diagnostics.Process.GetProcesses())
            using (p)
                try
                {
                    if (p.Id == Environment.ProcessId || p.MainWindowHandle == IntPtr.Zero || p.MainWindowTitle.Length == 0) continue;
                    string? title = null;
                    try { title = p.MainModule?.FileVersionInfo.FileDescription; } catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or FileNotFoundException) { }
                    open[p.ProcessName] = string.IsNullOrWhiteSpace(title) ? p.ProcessName : title.Trim();
                }
                catch (InvalidOperationException) { } // it has just been closed
        foreach (var (process, name) in open)
        {
            var item = new MenuItem { Header = name };
            item.Click += (_, _) => picked(process, name.Length > 24 ? process : name);
            menu.Items.Add(item);
        }
        if (open.Count > 0) menu.Items.Add(new Separator());
        var file = new MenuItem { Header = "انتخاب فایل برنامه…" };
        file.Click += (_, _) =>
        {
            var d = new OpenFileDialog { Filter = "برنامه|*.exe" };
            if (d.ShowDialog() == true) picked(Path.GetFileNameWithoutExtension(d.FileName), Path.GetFileNameWithoutExtension(d.FileName));
        };
        menu.Items.Add(file);
        menu.IsOpen = true;
    }

    // ------------------------------------------------------------------ the list both cards share

    private static (FrameworkElement View, Action<IEnumerable<QuickApp>> Add) Editor(Func<List<QuickApp>> current, Action<List<QuickApp>> save, int max, Action? resetAll)
    {
        var root = new StackPanel();
        var list = new StackPanel { Margin = new Thickness(0, 6, 0, 6) };
        void Change(Action<List<QuickApp>> edit)
        {
            var apps = current().Select(a => a.Clone()).ToList();
            edit(apps);
            if (apps.Count > max) Notifier.Show($"حداکثر {max} مورد جا می‌شود.");
            save(apps.Take(max).ToList());
            Fill();
        }
        void Add(IEnumerable<QuickApp> more) => Change(apps => apps.AddRange(more.Where(m => apps.All(a => !string.Equals(a.Target, m.Target, StringComparison.OrdinalIgnoreCase) || a.Args != m.Args))));

        void Fill()
        {
            list.Children.Clear();
            var apps = current();
            if (apps.Count == 0) list.Children.Add(StudioUi.Muted("فهرست خالی است؛ از دکمه‌های پایین اضافه کن."));
            for (int i = 0; i < apps.Count; i++)
            {
                int at = i;
                var app = apps[i];
                var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
                var buttons = new StackPanel { Orientation = Orientation.Horizontal };
                void Small(string text, string tip, Action click, bool enabled = true)
                {
                    var b = StudioUi.Button(text, click, "GhostButton");
                    b.ToolTip = tip; b.IsEnabled = enabled; b.Margin = new Thickness(4, 0, 0, 0); b.Padding = new Thickness(9, 4, 9, 4);
                    System.Windows.Automation.AutomationProperties.SetName(b, $"{tip} {app.Name}");
                    buttons.Children.Add(b);
                }
                Small("▲", "بالاتر", () => Change(a => (a[at - 1], a[at]) = (a[at], a[at - 1])), at > 0);
                Small("▼", "پایین‌تر", () => Change(a => (a[at + 1], a[at]) = (a[at], a[at + 1])), at < apps.Count - 1);
                Small("نام", "تغییر نام", () => { if (InputDialog.Ask("نام", "نامی که در منو دیده می‌شود:", app.Name) is { } n) Change(a => a[at].Name = n); });
                Small("آیکون", "تغییر آیکون", () =>
                {
                    if (InputDialog.Ask("آیکون", "یک ایموجی بگذار (Win + نقطه). برای برگشت به آیکون اصلی بنویس: 0", app.Icon ?? "") is { } n) Change(a => a[at].Icon = n == "0" ? null : n);
                });
                Small("✕", "حذف", () => Change(a => a.RemoveAt(at)));
                DockPanel.SetDock(buttons, Dock.Right);
                row.Children.Add(buttons);
                var icon = new ContentControl { Width = 30, Height = 28, VerticalAlignment = VerticalAlignment.Center, Focusable = false };
                ShowIcon(icon, app, 24);
                DockPanel.SetDock(icon, Dock.Left);
                row.Children.Add(icon);
                row.Children.Add(new TextBlock { Text = app.Name, Margin = new Thickness(8, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = app.Target });
                if (app.Target.StartsWith(KeySender.Prefix, StringComparison.Ordinal)) ((TextBlock)row.Children[^1]).Text += "   ·   " + FileKinds.Ltr(app.Target[KeySender.Prefix.Length..]);
                list.Children.Add(row);
            }
        }
        Fill();
        root.Children.Add(list);

        var add = new WrapPanel();
        add.Children.Add(StudioUi.Button("＋ از برنامه‌های نصب‌شده", () => { if (AppPicker.Pick() is { Count: > 0 } picked) Add(picked); }, "AccentButton"));
        add.Children.Add(StudioUi.Button("＋ فایل", () =>
        {
            var d = new OpenFileDialog { Multiselect = true, DereferenceLinks = false, Filter = "برنامه و میانبر|*.exe;*.lnk;*.url;*.bat;*.cmd|همه فایل‌ها|*.*" };
            if (d.ShowDialog() == true) Add(d.FileNames.Select(FromPath));
        }));
        add.Children.Add(StudioUi.Button("＋ پوشه", () => { if (ShellActions.PickFolder() is { } f) Add(new[] { FromPath(f) }); }));
        add.Children.Add(StudioUi.Button("＋ کلید میانبر", () =>
        {
            if (InputDialog.Ask("کلید میانبر", "کلیدها را با + بنویس؛ مثل Ctrl+Shift+S یا F5:") is not { Length: > 0 } keys) return;
            if (KeySender.Parse(keys) == null) { Notifier.Show("این میانبر شناخته نشد. نمونهٔ درست: Ctrl+Shift+S"); return; }
            if (InputDialog.Ask("نام", "نامی که در منو دیده می‌شود:", keys.Trim()) is { } name) Add(new[] { new QuickApp { Name = name, Target = KeySender.Prefix + keys.Trim() } });
        }));
        add.Children.Add(StudioUi.Button("＋ سایت", () =>
        {
            if (InputDialog.Ask("افزودن سایت", "نشانی سایت:", "https://") is not { } url) return;
            if (!url.Contains("://")) url = "https://" + url;
            if (Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" && u!.Host.Length > 0) Add(new[] { new QuickApp { Name = QuickApps.NameOf(url), Target = url } });
            else Notifier.Show("نشانی سایت درست نیست.");
        }));
        var tools = StudioUi.Button("＋ ابزار نگارخانه", () => { });
        tools.Click += (_, _) =>
        {
            var menu = new ContextMenu { PlacementTarget = tools, FlowDirection = FlowDirection.RightToLeft };
            foreach (var t in QuickApps.Tools)
            {
                var item = new MenuItem { Header = t.Icon + "  " + t.Name };
                item.Click += (_, _) => Add(new[] { t.Clone() });
                menu.Items.Add(item);
            }
            menu.IsOpen = true;
        };
        add.Children.Add(tools);
        if (resetAll != null) add.Children.Add(StudioUi.Button("بازنشانی فهرست", () =>
        {
            if (MessageBox.Show("فهرست به حالت اولیه برگردد؟ موردهایی که اضافه کرده‌ای پاک می‌شوند.", "نگارخانه", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            resetAll();
            Fill();
        }, "GhostButton"));
        root.Children.Add(add);
        return (root, Add);
    }

    private static QuickApp FromPath(string path) => new() { Name = QuickApps.NameOf(path), Target = path };

    /// <summary>Puts the entry's emoji or shell icon into <paramref name="host"/>; slow shell icons arrive a moment later.</summary>
    public static void ShowIcon(ContentControl host, QuickApp app, double size)
    {
        TextBlock Emoji(string text) => new() { Text = text, FontSize = size * .8, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        host.HorizontalContentAlignment = HorizontalAlignment.Center;
        host.VerticalContentAlignment = VerticalAlignment.Center;
        if (QuickApps.IconSource(app) is not { } source) { host.Content = Emoji(app.Icon ?? QuickApps.FallbackIcon(app)); return; }
        host.Content = Emoji(QuickApps.FallbackIcon(app));
        var dispatcher = host.Dispatcher;
        IconThread.Run(() =>
        {
            var image = ShellThumbnailService.TryGetShellImage(source, 64, iconOnly: true);
            if (image == null) return;
            dispatcher.BeginInvoke(() =>
            {
                var picture = new Image { Source = image, Width = size, Height = size, Stretch = Stretch.Uniform, FlowDirection = FlowDirection.LeftToRight };
                RenderOptions.SetBitmapScalingMode(picture, BitmapScalingMode.HighQuality);
                host.Content = picture;
            });
        });
    }

    /// <summary>The shell wants an STA thread for icons; a missing network drive must not freeze the menu.</summary>
    private static class IconThread
    {
        private static readonly System.Collections.Concurrent.BlockingCollection<Action> Work = new();
        static IconThread()
        {
            var t = new Thread(() =>
            {
                foreach (var job in Work.GetConsumingEnumerable())
                    try { job(); } catch (Exception ex) { AppLog.Warn("Quick icon: " + ex.Message); }
            }) { IsBackground = true, Name = "Negar.Icons" };
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
        }
        public static void Run(Action job) => Work.Add(job);
    }
}

/// <summary>Searchable list of installed programs (Start menu and Store apps) with multiple selection.</summary>
internal static class AppPicker
{
    public static List<QuickApp>? Pick()
    {
        var w = new Window { Title = "انتخاب برنامه", Width = 460, Height = 600, WindowStartupLocation = WindowStartupLocation.CenterScreen, ShowInTaskbar = true };
        ToolUi.Style(w);
        var shared = LauncherModule.SharedIndex;
        var index = shared ?? new LauncherIndex();
        var search = ToolUi.Input();
        search.ToolTip = "جستجوی نام برنامه";
        System.Windows.Automation.AutomationProperties.SetName(search, "جستجوی نام برنامه");
        var status = ToolUi.Label("در حال خواندن برنامه‌ها…", 12, ToolUi.Muted);
        var list = new ListBox { SelectionMode = SelectionMode.Multiple, Background = ToolUi.Surface, Foreground = ToolUi.Text, BorderBrush = ToolUi.Border, Margin = new Thickness(0, 10, 0, 10) };
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        var chosen = new Dictionary<string, QuickApp>(StringComparer.OrdinalIgnoreCase);
        bool filling = false;

        void Fill()
        {
            filling = true;
            list.Items.Clear();
            string q = LauncherIndex.Normalize(search.Text);
            var hits = index.Apps.Where(a => q.Length == 0 || LauncherIndex.Normalize(a.Title).Contains(q)).OrderBy(a => a.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
            foreach (var a in hits)
            {
                var item = new ListBoxItem { Content = a.Title, Tag = a, Padding = new Thickness(10, 7, 10, 7), Foreground = ToolUi.Text, IsSelected = chosen.ContainsKey(a.Target) };
                list.Items.Add(item);
            }
            filling = false;
            Count();
        }
        void Count() => status.Text = index.IsReady ? $"{list.Items.Count} برنامه · {chosen.Count} انتخاب‌شده" : "در حال خواندن برنامه‌ها…";
        list.SelectionChanged += (_, e) =>
        {
            if (filling) return;
            foreach (ListBoxItem i in e.AddedItems) if (i.Tag is LauncherResult r) chosen[r.Target] = new QuickApp { Name = r.Title, Target = r.Target };
            foreach (ListBoxItem i in e.RemovedItems) if (i.Tag is LauncherResult r) chosen.Remove(r.Target);
            Count();
        };
        search.TextChanged += (_, _) => Fill();
        void Updated() => w.Dispatcher.BeginInvoke(Fill);
        index.Updated += Updated;

        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(ToolUi.Button("افزودن", primary: true, (_, _) => w.DialogResult = true));
        buttons.Children.Add(ToolUi.Button("انصراف", onClick: (_, _) => w.DialogResult = false));
        var root = new DockPanel { Margin = new Thickness(18) };
        DockPanel.SetDock(search, Dock.Top); root.Children.Add(search);
        DockPanel.SetDock(buttons, Dock.Bottom); root.Children.Add(buttons);
        DockPanel.SetDock(status, Dock.Bottom); status.Margin = new Thickness(0, 0, 0, 10); root.Children.Add(status);
        root.Children.Add(list);
        w.Content = root;
        w.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; w.DialogResult = false; } };
        w.Loaded += (_, _) => { search.Focus(); index.Warm(files: false); Fill(); };
        try { return w.ShowDialog() == true ? chosen.Values.ToList() : null; }
        finally
        {
            index.Updated -= Updated;
            if (shared == null) index.Dispose();
        }
    }
}
