using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Shamsa.Desktop;
using Shamsa.FolderStudio;
using Shamsa.Recording;
using Shamsa.Services;
using WDock = System.Windows.Controls.Dock;

namespace Shamsa.Views;

/// <summary>What the hub needs from the app shell (created once by App).</summary>
public sealed class HubActions
{
    public required Func<ToolsDashboardWindow> CreateDashboard { get; init; }
    public Action? OpenShelf { get; init; }
    public Action? DemoDonut { get; init; }
    public Action? OrganizeDownloadsNow { get; init; }
    public Action? ExitApp { get; init; }
}

/// <summary>
/// «نگارخانه»: the single main window. A right-hand (RTL) sidebar groups every feature — files, capture,
/// folders, the whole desktop studio, Windows personalisation, settings and help — and pages are created
/// lazily on first visit and then cached. Only Shamsa's own windows are re-parented here; nothing on the
/// user's desktop is read for this window.
/// </summary>
public sealed class MainHubWindow : Window
{
    /// <summary>Set by App so feature code (e.g. DesktopFeature.ShowStudio) can open a hub page.</summary>
    public static Action<string>? Opener { get; set; }

    public const string AppTitle = "نگارخانه";
    private const string IconFont = "Segoe Fluent Icons, Segoe MDL2 Assets";
    private const string GuideUrl = "https://github.com/seyedebrahim0211-oss/Shamsa/blob/main/docs/USER_GUIDE_FA.md";

    private sealed record Group(string Id, string Title);

    private sealed class HubPage
    {
        public required string Id { get; init; }
        public required string Group { get; init; }
        public required string Glyph { get; init; }
        public required string Title { get; init; }
        public string Subtitle { get; init; } = "";
        public string Keywords { get; init; } = "";
        public required Func<FrameworkElement> Factory { get; init; }
        /// <summary>Wrap in a ScrollViewer (pages whose content has no scroller of its own).</summary>
        public bool Scroll { get; init; }
        /// <summary>Rebuild on every visit (cheap status pages).</summary>
        public bool Volatile { get; init; }
        /// <summary>Hosted by the shared desktop-studio view; value = its page id.</summary>
        public string? DesktopPage { get; init; }
        public RadioButton? Nav { get; set; }
    }

    private static readonly Group[] Groups =
    {
        new("home", "خانه"),
        new("files", "فایل‌ها"),
        new("capture", "ضبط و تصویر"),
        
        new("desktop", "دسکتاپ"),
        new("advanced", "دسکتاپ · پیشرفته"),
        new("settings", "تنظیمات و راهنما"),
        
    };

    private readonly HubActions _actions;
    private readonly List<HubPage> _pages = new();
    private readonly Dictionary<string, FrameworkElement> _cache = new();
    private readonly Dictionary<string, Expander> _sections = new();
    private readonly Dictionary<string, TextBlock> _groupHeaders = new();

    private ToolsDashboardWindow? _dashboard;
    private RecorderWindow? _recorder;
    private FolderStudioWindow? _folderStudio;
    private DesktopStudioView? _desktopView;

    // chrome
    private readonly ColumnDefinition _sideColumn = new() { Width = new GridLength(248) };
    private readonly StackPanel _navPanel = new() { Margin = new Thickness(10, 4, 10, 8) };
    private readonly TextBox _search = new();
    private readonly TextBlock _searchHint = new();
    private readonly Grid _searchRow = new();
    private readonly StackPanel _brandText = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
    private readonly DockPanel _brand = new();
    private readonly StackPanel _brandRow = new();
    private readonly Button _collapseButton = new();
    private readonly Button _exitButton = new();
    private readonly Button _restore = new();
    private readonly TextBlock _restoreLabel = new();
    private readonly TextBlock _title = new();
    private readonly TextBlock _subtitle = new();
    private readonly FrameworkElement _headerBlock;
    private readonly ContentControl _host = new() { Focusable = false };
    private bool _collapsed;
    private string _currentId = "home";
    private bool _syncingNav;

    public string CurrentPageId => _currentId;

    public MainHubWindow(HubActions actions)
    {
        _actions = actions;
        Title = AppTitle;
        MinWidth = 980; MinHeight = 640;
        var work = SystemParameters.WorkArea;
        Width = Math.Max(MinWidth, Math.Min(1320, work.Width - 40));
        Height = Math.Max(MinHeight, Math.Min(840, work.Height - 40));
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FlowDirection = FlowDirection.LeftToRight;
        SetResourceReference(BackgroundProperty, "BgBrush");
        SetResourceReference(ForegroundProperty, "TextBrush");
        SetResourceReference(FontFamilyProperty, "UiFont");
        FontSize = 13.5;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        UseLayoutRounding = true;
        try { Icon = new BitmapImage(new Uri("pack://application:,,,/Shamsa;component/Assets/Shamsa.ico")); } catch { }
        SourceInitialized += (_, _) => ApplyDarkTitleBar();

        RegisterPages();

        var root = new Grid { FlowDirection = FlowDirection.RightToLeft };
        root.ColumnDefinitions.Add(_sideColumn);
        root.ColumnDefinitions.Add(new ColumnDefinition());
        root.Children.Add(BuildSidebar());

        // ---- content
        var content = new Grid { Margin = new Thickness(28, 20, 28, 16) };
        content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        content.RowDefinitions.Add(new RowDefinition());
        _headerBlock = BuildHeader();
        content.Children.Add(_headerBlock);
        Grid.SetRow(_host, 1);
        content.Children.Add(_host);
        Grid.SetColumn(content, 1);
        root.Children.Add(content);
        Content = root;

        PreviewKeyDown += OnPreviewKeyDown;
        AllowDrop = true;
        DragOver += (_, e) => { e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; };
        Drop += OnFilesDropped;
        Navigate("home");
        if (!SettingsService.Current.TourSeen)
        {
            // First run (or first run after this update): open the visual tour once.
            Navigate("help");
            SettingsService.Update(x => x.TourSeen = true);
        }
        if (SettingsService.Current.HubSidebarCollapsed) SetCollapsed(true, persist: false);
    }

    // ================================================================== registry

    private void RegisterPages()
    {
        Add(new HubPage
        {
            Id = "home", Group = "home", Glyph = "", Title = "نمای کلی",
            Subtitle = "همه امکانات نگارخانه در یک نگاه؛ هر کارت را روشن/خاموش کن یا برای جزئیات واردش شو.",
            Keywords = "home overview dashboard خانه داشبورد وضعیت", Factory = BuildHome, Scroll = true, Volatile = true
        });

        // ---- files
        Add(new HubPage
        {
            Id = "files.preview", Group = "files", Glyph = "", Title = "پیش‌نمایش‌ها و کارت پوشه",
            Subtitle = "مکث موس روی ویدیو، تصویر، سند یا پوشه در Explorer و دسکتاپ؛ اندازه، تأخیر و ظاهر کارت شیشه‌ای پوشه.",
            Keywords = "preview hover video image document pdf word folder card glass پیش‌نمایش ویدیو تصویر سند پوشه کارت شیشه‌ای تأخیر اندازه",
            Scroll = true, Factory = () => Stack(Dash().DetachNamed("SecPreview"), Dash().DetachNamed("SecFolderCard"))
        });
        Add(new HubPage
        {
            Id = "files.donut", Group = "files", Glyph = "", Title = "منوی دایره‌ای و قفسه",
            Subtitle = "تبدیل سریع با Ctrl + کشیدن فایل یا شورتکات، و قفسه موقت برای جمع کردن فایل‌ها از چند پوشه.",
            Keywords = "donut radial menu shortcut alt+q shelf drop منوی دایره‌ای شورتکات قفسه موقت",
            Scroll = true, Factory = BuildDonutPage
        });
        Add(new HubPage
        {
            Id = "files.organize", Group = "files", Glyph = "", Title = "مرتب‌سازی هوشمند",
            Subtitle = "دسته‌بندی فایل‌های یک پوشه (مثل Downloads) با پیش‌نمایش و بازگردانی کامل.",
            Keywords = "organize sort downloads auto مرتب‌سازی دسته‌بندی دانلود خودکار",
            Factory = BuildOrganizePage
        });
        Add(new HubPage
        {
            Id = "files.rename", Group = "files", Glyph = "", Title = "تغییر نام گروهی",
            Subtitle = "تغییر نام ده‌ها فایل با الگو، شماره‌گذاری و پیش‌نمایش پیش از اجرا.",
            Keywords = "rename batch تغییر نام گروهی الگو", Factory = () => Dash().DetachTab(2) ?? Empty()
        });
        Add(new HubPage
        {
            Id = "files.duplicates", Group = "files", Glyph = "", Title = "فایل‌های تکراری",
            Subtitle = "پیدا کردن نسخه‌های تکراری با مقایسه محتوا و انتقال امن به سطل بازیافت.",
            Keywords = "duplicates duplicate hash تکراری", Factory = () => Dash().DetachTab(3) ?? Empty()
        });
        Add(new HubPage
        {
            Id = "files.convert", Group = "files", Glyph = "", Title = "مبدل و کم‌حجم‌سازی",
            Subtitle = "تبدیل ویدیو، صدا، تصویر و فشرده‌سازی؛ کاملاً آفلاین.",
            Keywords = "convert converter compress mp4 mp3 gif webp zip ffmpeg مبدل تبدیل کم‌حجم",
            Factory = () => Dash().DetachTab(4) ?? Empty()
        });

        Add(new HubPage
        {
            Id = "files.flows", Group = "files", Glyph = "\uE8FD", Title = "دستور کار خودکار",
            Subtitle = "چند کار را یک بار انتخاب کنید؛ بعد با یک کلیک یا با انداختن فایل در یک پوشه، همه پشت سر هم انجام می‌شود.",
            Keywords = "workflow automation batch watch folder flow دستور کار خودکار زنجیره پوشه ایتا کاور زیرنویس واترمارک",
            Scroll = true, Factory = WorkflowPage.CreateHosted
        });
        Add(new HubPage
        {
            Id = "files.media", Group = "files", Glyph = "\uE91B", Title = "واترمارک و ابزارهای رسانه",
            Subtitle = "طراحی واترمارک با پیش‌نمایش زنده و جابه‌جایی با موس، پریست‌های کم‌حجم‌سازی و ظاهر زیرنویس.",
            Keywords = "watermark logo preset subtitle media واترمارک لوگو پریست زیرنویس رسانه",
            Factory = MediaToolsSettingsWindow.CreateHosted
        });
        Add(new HubPage
        {
            Id = "files.queue", Group = "files", Glyph = "\uE9D5", Title = "صف کارها و ارسال به گوشی",
            Subtitle = "وضعیت تبدیل‌ها و واترمارک‌های در حال اجرا، و ارسال/دریافت فایل با گوشی در شبکهٔ خانگی.",
            Keywords = "queue jobs phone transfer send receive صف کار گوشی ارسال دریافت انتقال",
            Scroll = true, Factory = BuildQueuePage
        });

        // ---- capture / folders
        Add(new HubPage
        {
            Id = "capture.recorder", Group = "capture", Glyph = "", Title = "ضبط صفحه و اسکرین‌شات",
            Subtitle = "ضبط کل صفحه، ناحیه یا یک پنجره با صدا، مکث، نمایش کلیک‌ها، میانبرها و فرمان صوتی.",
            Keywords = "record recorder screen screenshot capture video audio ضبط صفحه اسکرین‌شات فیلم صدا",
            Factory = BuildRecorderPage
        });
        Add(new HubPage
        {
            Id = "folders.studio", Group = "files", Glyph = "", Title = "استودیو پوشه",
            Subtitle = "آیکون دلخواه برای پوشه‌ها و قفل پوشه‌های خصوصی با رمزنگاری AES-256.",
            Keywords = "folder icon lock password encrypt aes پوشه آیکون قفل رمز",
            Factory = BuildFolderStudioPage
        });

        // ---- desktop (one shared studio view)
        foreach (var p in DesktopStudioView.Pages)
            Add(new HubPage
            {
                Id = "desktop." + p.Id, Group = EssentialDesktop.Contains(p.Id) ? "desktop" : "advanced", Glyph = p.Glyph, Title = p.Title, Keywords = p.Keywords,
                DesktopPage = p.Id, Factory = () => DesktopView()
            });
        Add(new HubPage
        {
            Id = "personalize", Group = "desktop", Glyph = "", Title = "شخصی‌سازی ویندوز",
            Keywords = "personalize windows icons this pc recycle bin cursor شخصی‌سازی آیکون این رایانه سطل بازیافت نشانگر",
            DesktopPage = "personalize", Factory = () => DesktopView()
        });

        // ---- settings / help
        Add(new HubPage
        {
            Id = "settings", Group = "settings", Glyph = "", Title = "تنظیمات و به‌روزرسانی",
            Subtitle = "ظاهر و تم، به‌روزرسانی امن، موتور FFmpeg و اجرای خودکار با ویندوز.",
            Keywords = "settings theme update ffmpeg startup logs backup restore export import پشتیبان انتقال بازگردانی تنظیمات تم به‌روزرسانی اجرای خودکار لاگ",
            Scroll = true,
            Factory = () => Stack(Dash().DetachNamed("SecAppearance"), Dash().DetachNamed("SecUpdate"),
                                  Dash().DetachNamed("SecFfmpeg"), Dash().DetachNamed("SecSystem"), Shamsa.Desktop.SettingsTransfer.Card())
        });
        Add(new HubPage
        {
            Id = "help", Group = "settings", Glyph = "", Title = "راهنما و درباره",
            Subtitle = "راهنمای کامل فارسی، میانبرها و اطلاعات نسخه.",
            Keywords = "help guide about version shortcuts راهنما درباره نسخه میانبر", Factory = BuildHelpPage, Scroll = true
        });
    }

    private void Add(HubPage p) => _pages.Add(p);

    /// <summary>Desktop pages shown directly in the sidebar; the rest live in the folded «پیشرفته» section (and search).</summary>
    private static readonly HashSet<string> EssentialDesktop = new() { "home", "background", "theme", "widgets", "topbar", "dock", "fences", "launcher" };

    private HubPage? Find(string id) => _pages.FirstOrDefault(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

    /// <summary>Maps legacy arguments (--tab=N, --desktop-studio=page …) and aliases to hub page ids.</summary>
    public static string NormalizePageId(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return "home";
        id = id.Trim().ToLowerInvariant();
        if (int.TryParse(id, out int tab))
            return tab >= 0 && tab < ToolsDashboardWindow.TabPageIds.Length ? ToolsDashboardWindow.TabPageIds[tab] : "home";
        return id switch
        {
            "dashboard" or "guide" => "home",
            "recorder" or "record" or "capture" => "capture.recorder",
            "folder-studio" or "folders" or "folder" => "folders.studio",
            "desktop" or "desktop-studio" => "desktop.home",
            "organize" or "rename" or "duplicates" or "convert" or "preview" or "donut" => "files." + id,
            _ when DesktopStudioView.IsPage(id) && id != "home" => id == "personalize" ? "personalize" : "desktop." + id,
            _ => id
        };
    }

    // ================================================================== navigation

    /// <summary>Shows a page (creating it on first visit). Unknown ids fall back to the overview.</summary>
    public void Navigate(string id)
    {
        id = NormalizePageId(id);
        var page = Find(id) ?? Find("home")!;
        _currentId = page.Id;
        if (_sections.TryGetValue(page.Group, out var section)) section.IsExpanded = true;

        FrameworkElement view;
        if (page.DesktopPage != null)
        {
            var dv = DesktopView();
            view = dv;
            SetHeader(page.Title, page.Subtitle);
            dv.ShowPage(page.DesktopPage); // raises HeaderChanged with the page's own subtitle
        }
        else
        {
            if (page.Volatile || !_cache.TryGetValue(page.Id, out view!))
            {
                try { view = page.Factory(); }
                catch (Exception ex)
                {
                    AppLog.Error($"Hub page {page.Id} failed", ex);
                    view = Muted("این بخش بارگذاری نشد. جزئیات در گزارش برنامه ثبت شد.");
                }
                if (page.Scroll) view = new ScrollViewer { Content = view, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Padding = new Thickness(0, 0, 6, 0) };
                if (!page.Volatile) _cache[page.Id] = view;
            }
            SetHeader(page.Title, page.Subtitle);
        }

        if (!ReferenceEquals(_host.Content, view))
        {
            _host.Content = view;
            FadeIn(view);
        }
        if (view is ScrollViewer sv && page.Volatile) sv.ScrollToTop();

        _syncingNav = true;
        try { foreach (var p in _pages) if (p.Nav != null) p.Nav.IsChecked = ReferenceEquals(p, page); }
        finally { _syncingNav = false; }
        if (page.Nav is { } nav) Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => nav.BringIntoView());
    }

    /// <summary>Brings the hub to the front and opens a page.</summary>
    public void ShowPage(string id)
    {
        Navigate(id);
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    private static void FadeIn(UIElement e)
    {
        // A single cheap opacity animation (no transforms/blur) so page switches feel smooth on any GPU.
        var anim = new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(140)) { EasingFunction = new QuadraticEase() };
        e.BeginAnimation(OpacityProperty, anim);
    }

    private void SetHeader(string? title, string subtitle)
    {
        _headerBlock.Visibility = title == null ? Visibility.Collapsed : Visibility.Visible;
        _title.Text = title ?? "";
        _subtitle.Text = subtitle;
        _subtitle.Visibility = string.IsNullOrWhiteSpace(subtitle) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            if (_collapsed) SetCollapsed(false);
            _search.Focus();
            _search.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.B && Keyboard.Modifiers == ModifierKeys.Control)
        {
            SetCollapsed(!_collapsed);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && _search.IsKeyboardFocused && _search.Text.Length > 0)
        {
            _search.Text = "";
            e.Handled = true;
        }
    }

    // ================================================================== sidebar

    private UIElement BuildSidebar()
    {
        var side = new DockPanel();

        // brand: logo + name + collapse toggle.
        // The toggle is docked FIRST so it always keeps its space: in the narrow (icons-only) sidebar the
        // logo and the exit button are hidden, otherwise they pushed the toggle out of view and the
        // sidebar could never be opened again.
        var brand = _brand;
        brand.Margin = new Thickness(14, 14, 10, 10);
        brand.Height = 44;
        _collapseButton.Content = "";
        _collapseButton.ToolTip = "جمع/باز کردن نوار کناری (Ctrl+B)";
        _collapseButton.VerticalAlignment = VerticalAlignment.Center;
        TryStyle(_collapseButton, "HubIconButton");
        _collapseButton.Click += (_, _) => SetCollapsed(!_collapsed);
        DockPanel.SetDock(_collapseButton, WDock.Left);
        // In RTL the "Left" dock edge is the far (inner) side of the sidebar.
        _exitButton.Content = "";
        _exitButton.ToolTip = "خروج کامل از نگارخانه";
        _exitButton.VerticalAlignment = VerticalAlignment.Center;
        TryStyle(_exitButton, "HubIconButton");
        _exitButton.Click += (_, _) => _actions.ExitApp?.Invoke();
        DockPanel.SetDock(_exitButton, WDock.Left);
        brand.Children.Add(_collapseButton);
        brand.Children.Add(_exitButton);
        var logo = new Image { Width = 36, Height = 36, VerticalAlignment = VerticalAlignment.Center };
        RenderOptions.SetBitmapScalingMode(logo, BitmapScalingMode.HighQuality);
        try { logo.Source = new BitmapImage(new Uri("pack://application:,,,/Shamsa;component/Assets/Shamsa-logo.png")); } catch { }
        var brandRow = _brandRow;
        brandRow.Orientation = Orientation.Horizontal;
        brandRow.Children.Add(logo);
        var name = new TextBlock { Text = AppTitle, FontSize = 20, FontWeight = FontWeights.Bold, LineHeight = 26 };
        name.SetResourceReference(TextBlock.ForegroundProperty, "GoldBrush");
        _brandText.Children.Add(name);
        var tag = new TextBlock { Text = "دسکتاپ و فایل‌ها به سلیقه تو", FontSize = 11.5 };
        tag.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        _brandText.Children.Add(tag);
        brandRow.Children.Add(_brandText);
        brand.Children.Add(brandRow);
        DockPanel.SetDock(brand, WDock.Top);
        side.Children.Add(brand);

        // search
        _searchRow.Margin = new Thickness(14, 0, 14, 10);
        _search.Padding = new Thickness(30, 6, 8, 6);
        _search.MinHeight = 36;
        _search.ToolTip = "جستجوی همه بخش‌ها و تنظیمات (Ctrl+F)";
        _search.TextChanged += (_, _) => OnSearchChanged();
        _searchRow.Children.Add(_search);
        var glass = new TextBlock { Text = "", FontFamily = new FontFamily(IconFont), FontSize = 13, IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(10, 0, 0, 0) };
        glass.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        _searchRow.Children.Add(glass);
        _searchHint.Text = "جستجو در نگارخانه…";
        _searchHint.IsHitTestVisible = false;
        _searchHint.VerticalAlignment = VerticalAlignment.Center;
        _searchHint.Margin = new Thickness(32, 0, 8, 0);
        _searchHint.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        _searchRow.Children.Add(_searchHint);
        DockPanel.SetDock(_searchRow, WDock.Top);
        side.Children.Add(_searchRow);

        // footer: restore Windows desktop (always visible)
        var footer = new StackPanel { Margin = new Thickness(14, 8, 14, 14) };
        var divider = new Border { Height = 1.5, Margin = new Thickness(0, 0, 0, 10) };
        divider.SetResourceReference(Border.BackgroundProperty, "PersianDividerBrush");
        footer.Children.Add(divider);
        var restoreRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        restoreRow.Children.Add(new TextBlock { Text = "", FontFamily = new FontFamily(IconFont), FontSize = 14, VerticalAlignment = VerticalAlignment.Center });
        _restoreLabel.Text = "بازگردانی دسکتاپ ویندوز";
        _restoreLabel.Margin = new Thickness(8, 0, 0, 0);
        _restoreLabel.VerticalAlignment = VerticalAlignment.Center;
        restoreRow.Children.Add(_restoreLabel);
        _restore.Content = restoreRow;
        _restore.Padding = new Thickness(10, 9, 10, 9);
        _restore.ToolTip = "همه بخش‌های محیط دسکتاپ خاموش و تسک‌بار ویندوز فوراً برگردانده می‌شود";
        TryStyle(_restore, "DangerButton");
        _restore.Click += (_, _) =>
        {
            DesktopFeature.RestoreWindowsDesktop();
            _desktopView?.ReloadFromStore("دسکتاپ پیش‌فرض ویندوز بازگردانده شد");
            if (_currentId == "home") Navigate("home");
            Notifier.Show("دسکتاپ پیش‌فرض ویندوز بازگردانده شد.");
        };
        footer.Children.Add(_restore);
        DockPanel.SetDock(footer, WDock.Bottom);
        side.Children.Add(footer);

        // grouped navigation
        foreach (var g in Groups)
        {
            var members = _pages.Where(p => p.Group == g.Id).ToList();
            if (members.Count == 0) continue;
            var header = new TextBlock { Text = g.Title, FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(10, _navPanel.Children.Count == 0 ? 2 : 14, 10, 4) };
            header.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            _groupHeaders[g.Id] = header;
            var links = new StackPanel();
            if (members.Count > 1)
            {
                // Main sections start open so every feature is visible at a glance; only the advanced desktop list is folded.
                var section = new Expander { Header = header, Content = links, IsExpanded = g.Id != "advanced" };
                _sections[g.Id] = section;
                _navPanel.Children.Add(section);
            }
            else _navPanel.Children.Add(links);
            foreach (var p in members)
            {
                var nav = NavButton(p);
                p.Nav = nav;
                links.Children.Add(nav);
            }
        }
        var navScroll = new ScrollViewer { Content = _navPanel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
        side.Children.Add(navScroll);

        var border = new Border { Child = side, BorderThickness = new Thickness(0, 0, 1, 0) };
        border.SetResourceReference(Border.BackgroundProperty, "SidebarBrush");
        border.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        return border;
    }

    private RadioButton NavButton(HubPage p)
    {
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        var glyph = new TextBlock { Text = p.Glyph, FontFamily = new FontFamily(IconFont), FontSize = 15, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        glyph.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
        row.Children.Add(glyph);
        var label = new TextBlock { Text = p.Title, FontSize = 13.5, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(8, 0, 0, 0), Tag = "label" };
        Grid.SetColumn(label, 1);
        row.Children.Add(label);
        var rb = new RadioButton { Content = row, GroupName = "hubnav", ToolTip = p.Title };
        TryStyle(rb, "HubNavItem");
        rb.Checked += (_, _) => { if (!_syncingNav) Navigate(p.Id); };
        return rb;
    }

    private void SetCollapsed(bool collapsed, bool persist = true)
    {
        _collapsed = collapsed;
        _sideColumn.Width = new GridLength(collapsed ? 64 : 248);
        var vis = collapsed ? Visibility.Collapsed : Visibility.Visible;
        _brandText.Visibility = vis;
        _brandRow.Visibility = vis;          // logo would steal the toggle's room
        _exitButton.Visibility = vis;        // exit stays reachable from Help and the tray menu
        _brand.Margin = collapsed ? new Thickness(0, 14, 0, 10) : new Thickness(14, 14, 10, 10);
        _collapseButton.HorizontalAlignment = collapsed ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
        DockPanel.SetDock(_collapseButton, collapsed ? WDock.Top : WDock.Left);
        _searchRow.Visibility = vis;
        _restoreLabel.Visibility = vis;
        foreach (var header in _groupHeaders.Values) header.Visibility = vis;
        if (persist && SettingsService.Current.HubSidebarCollapsed != collapsed)
            SettingsService.Update(x => x.HubSidebarCollapsed = collapsed);
        foreach (var (gid, section) in _sections) section.IsExpanded = collapsed || gid != "advanced" || gid == Find(_currentId)?.Group;
        foreach (var p in _pages)
            if (p.Nav?.Content is Grid g)
            {
                g.ColumnDefinitions[1].Width = collapsed ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
                foreach (var tb in g.Children.OfType<TextBlock>().Where(t => "label".Equals(t.Tag))) tb.Visibility = vis;
            }
        _navPanel.Margin = collapsed ? new Thickness(8, 4, 8, 8) : new Thickness(10, 4, 10, 8);
        if (collapsed && _search.Text.Length > 0) _search.Text = "";
    }

    // ================================================================== search

    private static string Norm(string s) =>
        s.Replace('ي', 'ی').Replace('ك', 'ک').Replace("‌", "").Replace(" ", "").ToLowerInvariant();

    private IEnumerable<HubPage> Matches(string query)
    {
        var terms = query.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Norm).ToArray();
        return _pages.Where(p =>
        {
            string group = Groups.FirstOrDefault(g => g.Id == p.Group)?.Title ?? "";
            string hay = Norm(p.Title + p.Subtitle + p.Keywords + group);
            return terms.All(t => hay.Contains(t));
        });
    }

    private string _beforeSearch = "home";

    private void OnSearchChanged()
    {
        string q = _search.Text.Trim();
        _searchHint.Visibility = _search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (q.Length == 0)
        {
            foreach (var p in _pages) if (p.Nav != null) p.Nav.Visibility = Visibility.Visible;
            foreach (var section in _sections.Values) section.Visibility = Visibility.Visible;
            if (_host.Content is FrameworkElement { Tag: "search" }) Navigate(_beforeSearch);
            return;
        }
        if (_host.Content is not FrameworkElement { Tag: "search" }) _beforeSearch = _currentId;

        var hits = Matches(q).ToList();
        foreach (var p in _pages) if (p.Nav != null) p.Nav.Visibility = hits.Contains(p) ? Visibility.Visible : Visibility.Collapsed;
        foreach (var (gid, group) in _sections) { group.Visibility = hits.Any(p => p.Group == gid) ? Visibility.Visible : Visibility.Collapsed; group.IsExpanded = true; }

        var list = new StackPanel();
        if (hits.Count == 0)
            list.Children.Add(Muted("چیزی پیدا نشد. واژه دیگری امتحان کن؛ مثلاً «داک»، «آیکون»، «ضبط» یا «تم»."));
        foreach (var p in hits)
        {
            string group = Groups.FirstOrDefault(g => g.Id == p.Group)?.Title ?? "";
            list.Children.Add(ResultCard(p, group));
        }
        var sv = new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Tag = "search" };
        _host.Content = sv;
        SetHeader("نتیجه جستجو", $"{hits.Count.ToString().ToPersianDigits()} بخش برای «{q}»");
        _syncingNav = true;
        try { foreach (var p in _pages) if (p.Nav != null) p.Nav.IsChecked = false; }
        finally { _syncingNav = false; }
    }

    private UIElement ResultCard(HubPage p, string group)
    {
        var row = new DockPanel();
        var glyph = new TextBlock { Text = p.Glyph, FontFamily = new FontFamily(IconFont), FontSize = 20, Width = 40, VerticalAlignment = VerticalAlignment.Center };
        glyph.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
        DockPanel.SetDock(glyph, WDock.Left);
        row.Children.Add(glyph);
        var text = new StackPanel();
        var t = new TextBlock { Text = p.Title, FontSize = 15, FontWeight = FontWeights.SemiBold };
        text.Children.Add(t);
        text.Children.Add(Muted(group + (string.IsNullOrEmpty(p.Subtitle) ? "" : " · " + p.Subtitle)));
        row.Children.Add(text);
        var b = new Button { Content = row, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(14, 10, 14, 10), Margin = new Thickness(0, 0, 0, 8) };
        b.Click += (_, _) => { string id = p.Id; _search.Text = ""; Navigate(id); };
        return b;
    }

    // ================================================================== header

    private FrameworkElement BuildHeader()
    {
        var panel = new StackPanel { Margin = new Thickness(0, 0, 0, 14) };
        _title.FontSize = 22;
        _title.FontWeight = FontWeights.Bold;
        _title.TextWrapping = TextWrapping.Wrap;
        _title.LineHeight = 32;
        panel.Children.Add(_title);
        _subtitle.FontSize = 13.5;
        _subtitle.TextWrapping = TextWrapping.Wrap;
        _subtitle.LineHeight = 22;
        _subtitle.Margin = new Thickness(0, 2, 0, 0);
        _subtitle.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        panel.Children.Add(_subtitle);
        var divider = new Border { Height = 1.5, Margin = new Thickness(0, 12, 0, 0), HorizontalAlignment = HorizontalAlignment.Stretch };
        divider.SetResourceReference(Border.BackgroundProperty, "PersianDividerBrush");
        panel.Children.Add(divider);
        return panel;
    }

    // ================================================================== pages

    private ToolsDashboardWindow Dash()
    {
        if (_dashboard == null)
        {
            _dashboard = _actions.CreateDashboard();
            _dashboard.Host = this;
            _dashboard.NavigateRequested += id => Dispatcher.BeginInvoke(() => Navigate(id));
            // The dashboard's Window.Resources (title-bar styles) are not needed; theme resources are app-wide.
        }
        return _dashboard;
    }

    private DesktopStudioView DesktopView()
    {
        if (_desktopView == null)
        {
            _desktopView = new DesktopStudioView();
            _desktopView.HeaderChanged += (title, subtitle) =>
            {
                var page = Find(_currentId);
                SetHeader(title == null ? null : page?.Title ?? title, subtitle);
            };
            _desktopView.NavigateRequested += id => Navigate(NormalizePageId(id));
        }
        return _desktopView;
    }

    private FrameworkElement BuildRecorderPage()
    {
        _recorder ??= new RecorderWindow();
        return _recorder.DetachForHost(this) ?? Empty();
    }

    private FrameworkElement BuildFolderStudioPage()
    {
        _folderStudio ??= new FolderStudioWindow();
        return _folderStudio.DetachForHost(this) ?? Empty();
    }

    /// <summary>The folder studio page (created if needed) for Explorer verbs: add folders, lock a folder or open a vault.</summary>
    public FolderStudioWindow OpenFolderStudio(int tab = 0)
    {
        ShowPage("folders.studio");
        _folderStudio!.SelectTab(tab);
        return _folderStudio;
    }

    private FrameworkElement BuildOrganizePage()
    {
        var tab = Dash().DetachTab(1) ?? Empty();
        var auto = Dash().DetachNamed("SecAutoOrganize");
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition());
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        if (tab.Parent == null) grid.Children.Add(tab);
        if (auto != null)
        {
            auto.Margin = new Thickness(0, 10, 0, 0);
            Grid.SetRow(auto, 1);
            grid.Children.Add(auto);
        }
        return grid;
    }

    private FrameworkElement BuildDonutPage()
    {
        var stack = Stack(Dash().DetachNamed("SecDonut"));
        var card = HubCardPanel(out var body, "قفسه موقت و آزمایش منو", "فایل‌ها را از چند پوشه داخل قفسه شناور بینداز و یکجا به مقصد بکش یا ZIP کن.");
        var buttons = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        buttons.Children.Add(ActionButton("باز کردن قفسه موقت", "", _actions.OpenShelf, "GoldButton"));
        buttons.Children.Add(ActionButton("نمایش آزمایشی منوی دایره‌ای", "", _actions.DemoDonut, "AccentButton"));
        body.Children.Add(buttons);
        card.Margin = new Thickness(0, 12, 0, 12);
        stack.Children.Insert(0, DonutSettingsCards.Apps());
        stack.Children.Insert(1, DonutSettingsCards.Programs());
        stack.Children.Insert(2, DonutSettingsCards.Look(_actions.DemoDonut));
        stack.Children.Add(card);
        return stack;
    }

    private FrameworkElement BuildHelpPage()
    {
        var stack = new StackPanel();
        var tour = BuildTutorial();
        tour.Margin = new Thickness(0, 0, 0, 12);
        stack.Children.Add(tour);
        var guide = HubCardPanel(out var g, "راهنمای کامل فارسی", "همه امکانات نگارخانه قدم‌به‌قدم با تصویر: پیش‌نمایش‌ها، منوی دایره‌ای، ضبط صفحه، استودیو پوشه و استودیو دسکتاپ.");
        g.Children.Add(ActionButton("باز کردن راهنما در مرورگر", "", () =>
        {
            try { Process.Start(new ProcessStartInfo(GuideUrl) { UseShellExecute = true }); } catch (Exception ex) { AppLog.Warn("Guide: " + ex.Message); }
        }, "AccentButton"));
        guide.Margin = new Thickness(0, 0, 0, 12);
        stack.Children.Add(guide);

        var keys = HubCardPanel(out var k, "میانبرهای مهم");
        foreach (var (key, what) in new[]
        {
            ("مکث موس روی فایل", "پیش‌نمایش ویدیو، تصویر، سند یا پوشه"),
            ("Alt + Q", "منوی دایره‌ای روی فایل انتخاب‌شده؛ بدون فایل، حلقهٔ برنامه‌های خودت (قابل تغییر)"),
            ("Alt + Q داخل فتوشاپ، ورد…", "حلقهٔ ابزارهای همان برنامه؛ با Shift به برنامه‌های خودت می‌رود"),
            ("Ctrl + کشیدن فایل", "منوی دایره‌ای تبدیل سریع"),
            ("Ctrl + Alt + R / S", "شروع/توقف ضبط و اسکرین‌شات"),
            (Services.Transfer.TransferShortcut.Text ?? "بدون میانبر", "دریافت فایل از گوشی؛ فشار دوباره پنجره را کنار می‌گذارد (تغییر: انتقال نزدیک ← تنظیمات)"),
            ("Ctrl + F (در همین پنجره)", "جستجوی همه بخش‌ها و تنظیمات"),
        })
        {
            var row = new Grid { Margin = new Thickness(0, 3, 0, 3) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(200) });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            var kt = new TextBlock { Text = key, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
            kt.SetResourceReference(TextBlock.ForegroundProperty, "GoldBrush");
            row.Children.Add(kt);
            var wt = new TextBlock { Text = what, TextWrapping = TextWrapping.Wrap };
            Grid.SetColumn(wt, 1);
            row.Children.Add(wt);
            k.Children.Add(row);
        }
        keys.Margin = new Thickness(0, 0, 0, 12);
        stack.Children.Add(keys);

        var v = typeof(MainHubWindow).Assembly.GetName().Version;
        var about = HubCardPanel(out var a, "درباره نگارخانه");
        a.Children.Add(Muted($"نسخه {(v == null ? "" : $"{v.Major}.{v.Minor}.{v.Build}").ToPersianDigits()} · همه پردازش‌ها روی رایانه خودت انجام می‌شود؛ اینترنت فقط برای به‌روزرسانی، آب‌وهوا و ابزارهای اختیاری."));
        var exit = ActionButton("خروج کامل از برنامه", "", _actions.ExitApp, "GhostButton");
        exit.Margin = new Thickness(0, 10, 0, 0);
        a.Children.Add(exit);
        stack.Children.Add(about);
        return stack;
    }

    // ---------------------------------------------------------------- drag & drop

    /// <summary>Files dropped anywhere on the window: a short menu of the actions that apply to them.</summary>
    private void OnFilesDropped(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] dropped) return;
        // Pages that take drops themselves (organize, rename, …) mark the event handled before it bubbles here.
        if (e.Handled) return;
        var files = dropped.Where(f => File.Exists(f) || Directory.Exists(f)).Take(500).ToArray();
        if (files.Length == 0) return;
        e.Handled = true;

        var menu = new ContextMenu { FlowDirection = FlowDirection.RightToLeft, Placement = PlacementMode.MousePoint };
        var header = new MenuItem { Header = $"{files.Length.ToString().ToPersianDigits()} مورد — چه کنم؟", IsEnabled = false, FontWeight = FontWeights.SemiBold };
        menu.Items.Add(header);
        menu.Items.Add(new Separator());
        int shown = 0;
        foreach (var (action, label) in new[]
        {
            ("compress:smart", "کم‌حجم‌سازی هوشمند"), ("compress:tg", "کم‌حجم برای تلگرام"), ("compress:eitaa", "کم‌حجم برای ایتا (زیر ۲۰ مگابایت)"), ("mp4", "تبدیل به MP4"), ("mp3", "استخراج صدا (MP3)"),
            ("jpg", "تبدیل به JPG"), ("webp", "تبدیل به WEBP"), ("cover", "کاور ویدیو…"), ("split", "تقسیم به قسمت‌های زیر ۲۰ مگابایت"), ("autosub", "زیرنویس خودکار فارسی…"), ("watermark", "واترمارک"), ("pdf", "ساخت PDF از تصاویر"),
            ("pdfmerge", "ادغام PDFها"), ("strip", "حذف اطلاعات مکان (EXIF)"), ("zip", "فشرده‌سازی ZIP")
        })
        {
            bool applies;
            try { applies = ConverterService.IsApplicable(files, action); } catch { applies = false; }
            if (!applies) continue;
            var item = new MenuItem { Header = label };
            string a = action;
            item.Click += (_, _) =>
            {
                try { if (MediaActions.Start(a, files) != null) Notifier.Show($"«{label}» در صف کارها قرار گرفت."); }
                catch (Exception ex) { AppLog.Error("Hub drop action failed", ex); }
            };
            menu.Items.Add(item);
            shown++;
        }
        if (shown == 0) menu.Items.Add(new MenuItem { Header = "کاری برای این نوع فایل در دسترس نیست", IsEnabled = false });
        menu.Items.Add(new Separator());
        var shelf = new MenuItem { Header = "باز کردن قفسهٔ موقت" };
        shelf.Click += (_, _) => _actions.OpenShelf?.Invoke();
        menu.Items.Add(shelf);
        menu.IsOpen = true;
    }

    // ---------------------------------------------------------------- tutorial

    private sealed record TourStep(string Image, string Title, string Body, string? PageId, string Tip);

    private static readonly TourStep[] Tour =
    {
        new("dashboard-guide", "خوش آمدید به نگارخانه", "همهٔ امکانات در نوار کناری سمت راست دسته‌بندی شده‌اند. اگر چیزی را پیدا نکردید، Ctrl+F بزنید و اسمش را بنویسید؛ مثلاً «داک» یا «واترمارک».", "home", "نوار کناری با Ctrl+B جمع و باز می‌شود."),
        new("preview-word", "پیش‌نمایش کنار موس", "موس را روی ویدیو، عکس، Word، Excel، PDF یا پوشه در Explorer نگه دارید؛ بدون باز کردن فایل، محتوایش کنار موس نمایش داده می‌شود.", "files.preview", "تأخیر و اندازهٔ پنجره در همین بخش قابل تنظیم است."),
        new("dashboard-converter", "تبدیل و کم‌حجم‌سازی", "فایل را با Ctrl بکشید تا منوی دایره‌ای باز شود، یا از راست‌کلیک Explorer گزینهٔ «نگارخانه» را بزنید. همه چیز آفلاین انجام می‌شود.", "files.convert", "پریست‌های خودتان را در «واترمارک و ابزارهای رسانه» بسازید."),
        new("dashboard-organize", "مرتب‌سازی هوشمند", "پوشهٔ شلوغی مثل Downloads را انتخاب کنید؛ پیش از جابه‌جایی پیش‌نمایش می‌بینید و هر وقت خواستید همه چیز برمی‌گردد.", "files.organize", "حالت خودکار پوشه را همیشه مرتب نگه می‌دارد."),
        new("recorder", "ضبط صفحه و اسکرین‌شات", "کل صفحه، یک ناحیه یا یک پنجره را با صدا ضبط کنید. Ctrl+Alt+R شروع/توقف و Ctrl+Alt+S اسکرین‌شات است.", "capture.recorder", "نمایش کلیک‌ها برای ویدیوی آموزشی عالی است."),
        new("folder-studio", "استودیو پوشه", "به پوشه‌ها آیکون دلخواه بدهید یا پوشه‌های خصوصی را با رمز AES-256 قفل کنید.", "folders.studio", "رمز را جایی یادداشت کنید؛ بدون آن پوشه باز نمی‌شود."),
        new("studio-home", "محیط دسکتاپ", "پس‌زمینه، تم و ویجت‌ها هر کدام بخش جدا دارند؛ محیط کامل (نوار بالا و داک) هم با یک کلیک روشن می‌شود. دکمهٔ «بازگردانی دسکتاپ ویندوز» پایین نوار کناری همیشه همه چیز را برمی‌گرداند.", "desktop.home", "تنظیمات جزئی‌تر در بخش «دسکتاپ · پیشرفته» است."),
        new("widgets-preview", "ویجت‌ها", "یک «ست آماده» بزنید یا تقویم شمسی، اوقات شرعی، آب‌وهوا و ساعت را تک‌تک روی دسکتاپ بگذارید و با موس جابه‌جا کنید.", "desktop.widgets", "ظاهرهای شیشه‌ای در همین بخش است."),
        new("studio-dock", "داک و جستجوی سریع", "برنامه‌های پرکاربرد را در داک پین کنید و با Ctrl+Alt+Space هر برنامه یا فایلی را سریع پیدا کنید.", "desktop.dock", "روی هر آیکون داک راست‌کلیک کنید."),
    };

    private static ImageSource? TourImage(string name)
    {
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.UriSource = new Uri($"pack://application:,,,/Shamsa;component/docs/images/guide/{name}.png");
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = 1100;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch { return null; }
    }

    /// <summary>In-app visual tour: big screenshot, short text, step dots, previous/next and a «try it» jump.</summary>
    private FrameworkElement BuildTutorial()
    {
        int index = 0;
        var card = HubCardPanel(out var body, "آموزش تصویری قدم‌به‌قدم");
        var grid = new Grid { Margin = new Thickness(0, 8, 0, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 240 });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.4, GridUnitType.Star) });

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var counter = new TextBlock { FontSize = 12, FontWeight = FontWeights.SemiBold };
        counter.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
        var title = new TextBlock { FontSize = 21, FontWeight = FontWeights.Bold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 8) };
        var desc = new TextBlock { FontSize = 14, LineHeight = 24, TextWrapping = TextWrapping.Wrap };
        var tip = new TextBlock { FontSize = 12.5, LineHeight = 20, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) };
        tip.SetResourceReference(TextBlock.ForegroundProperty, "GoldBrush");
        var dots = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 16, 0, 12) };
        var nav = new WrapPanel();
        var prev = new Button { Content = "قبلی", Padding = new Thickness(14, 7, 14, 7), Margin = new Thickness(0, 0, 8, 8) };
        var next = new Button { Content = "بعدی", Padding = new Thickness(18, 7, 18, 7), Margin = new Thickness(0, 0, 8, 8) };
        TryStyle(next, "AccentButton");
        var tryIt = new Button { Content = "امتحانش کن ←", Padding = new Thickness(14, 7, 14, 7), Margin = new Thickness(0, 0, 8, 8) };
        TryStyle(tryIt, "GoldButton");
        nav.Children.Add(prev);
        nav.Children.Add(next);
        nav.Children.Add(tryIt);
        foreach (var e in new UIElement[] { counter, title, desc, tip, dots, nav }) text.Children.Add(e);
        grid.Children.Add(text);

        var image = new Image { Stretch = Stretch.Uniform, MaxHeight = 380 };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        var frame = new Border { CornerRadius = new CornerRadius(12), ClipToBounds = true, Child = image, BorderThickness = new Thickness(1), Cursor = Cursors.Hand, ToolTip = "برای قدم بعد کلیک کنید" };
        frame.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        Grid.SetColumn(frame, 2);
        grid.Children.Add(frame);
        body.Children.Add(grid);

        void Show(int i)
        {
            index = (i + Tour.Length) % Tour.Length;
            var s = Tour[index];
            counter.Text = $"قدم {(index + 1).ToString().ToPersianDigits()} از {Tour.Length.ToString().ToPersianDigits()}";
            title.Text = s.Title;
            desc.Text = s.Body;
            tip.Text = "نکته: " + s.Tip;
            image.Source = TourImage(s.Image);
            frame.Visibility = image.Source == null ? Visibility.Collapsed : Visibility.Visible;
            prev.IsEnabled = index > 0;
            next.Content = index == Tour.Length - 1 ? "از اول" : "بعدی";
            tryIt.Visibility = s.PageId is null or "home" ? Visibility.Collapsed : Visibility.Visible;
            dots.Children.Clear();
            for (int d = 0; d < Tour.Length; d++)
            {
                int target = d;
                var dot = new Border { Width = d == index ? 22 : 8, Height = 8, CornerRadius = new CornerRadius(4), Margin = new Thickness(0, 0, 6, 0), Cursor = Cursors.Hand };
                dot.SetResourceReference(Border.BackgroundProperty, d == index ? "AccentBrush" : "BorderBrush");
                dot.MouseLeftButtonUp += (_, _) => Show(target);
                dots.Children.Add(dot);
            }
            FadeIn(grid);
        }

        prev.Click += (_, _) => Show(index - 1);
        next.Click += (_, _) => Show(index + 1);
        frame.MouseLeftButtonUp += (_, _) => Show(index + 1);
        tryIt.Click += (_, _) => { if (Tour[index].PageId is { } id) Navigate(id); };
        card.Focusable = true;
        card.KeyDown += (_, e) =>
        {
            // RTL: the left arrow moves forward.
            if (e.Key == Key.Left) { Show(index + 1); e.Handled = true; }
            else if (e.Key == Key.Right) { Show(index - 1); e.Handled = true; }
        };
        Show(0);
        return card;
    }

    private FrameworkElement BuildQueuePage()
    {
        var stack = new StackPanel();
        var q = HubCardPanel(out var qb, "صف کارهای رسانه", "تبدیل، کم‌حجم‌سازی و واترمارک‌ها پشت سر هم اجرا می‌شوند؛ پیشرفت، لغو و باز کردن پوشهٔ خروجی در پنجرهٔ صف است.");
        qb.Children.Add(ActionButton("نمایش صف کارها", "\uE9D5", JobQueueWindow.ShowQueue, "AccentButton"));
        q.Margin = new Thickness(0, 0, 0, 12);
        stack.Children.Add(q);
        var phone = HubCardPanel(out var pb, "ارسال و دریافت با گوشی", "فقط در شبکهٔ خانگی یا کاری مطمئن استفاده کنید؛ ذخیرهٔ هر فایل دریافتی تأیید شما را می‌خواهد.");
        var row = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        row.Children.Add(ActionButton("ارسال محلی · LocalSend یا QR", "\uE8EA", PhoneWindow.Pick, "GoldButton"));
        row.Children.Add(ActionButton("دریافت از گوشی", "\uE896", PhoneWindow.Receive));
        pb.Children.Add(row);
        phone.Margin = new Thickness(0, 0, 0, 12);
        stack.Children.Add(phone);
        var tools = HubCardPanel(out var tb, "ابزارهای شناور", "پنل سریع (ساعت، کارها، تمرکز) و قفسهٔ موقت برای جمع کردن فایل‌ها از چند پوشه.");
        var trow = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        trow.Children.Add(ActionButton("پنل سریع", "\uE945", QuickPanel.Open));
        trow.Children.Add(ActionButton("قفسهٔ موقت", "\uE7B8", _actions.OpenShelf));
        trow.Children.Add(ActionButton("جستجوی سریع", "\uE721", DesktopFeature.ShowLauncher));
        tb.Children.Add(trow);
        stack.Children.Add(tools);
        return stack;
    }

    // ---------------------------------------------------------------- home

    private FrameworkElement BuildHome()
    {
        var root = new StackPanel();
        var s = SettingsService.Current;
        var d = DesktopSettingsStore.Current;

        // quick actions
        // first-run style welcome: one obvious next step instead of a wall of buttons
        var welcome = HubCardPanel(out var wb, "تازه‌وارد هستید؟", "در چند قدم تصویری با همهٔ امکانات آشنا شوید؛ هر قدم دکمهٔ «امتحانش کن» دارد که مستقیم همان بخش را باز می‌کند.");
        var wrow = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        wrow.Children.Add(ActionButton("شروع آموزش تصویری", "\uE768", () => Navigate("help"), "GoldButton"));
        wrow.Children.Add(ActionButton("جستجو در همه بخش‌ها (Ctrl+F)", "\uE721", () => { if (_collapsed) SetCollapsed(false); _search.Focus(); }));
        wb.Children.Add(wrow);
        welcome.Margin = new Thickness(0, 0, 0, 14);
        root.Children.Add(welcome);

        var quickTitle = new TextBlock { Text = "کارهای پرتکرار", FontSize = 14, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 8) };
        quickTitle.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        root.Children.Add(quickTitle);
        var quick = new WrapPanel { Margin = new Thickness(0, 0, 0, 14) };
        quick.Children.Add(ActionButton("اسکرین‌شات", "\uE722", () => RecorderFeature.TakeScreenshot(), "AccentButton"));
        quick.Children.Add(ActionButton("گزارشگر مراسم و تولید محتوا", "\uE768", () => new EventStudio().Show(), "AccentButton"));
        quick.Children.Add(ActionButton("استودیوی هوشمند عکس", "\uE790", PhotoStudio.Pick));
        quick.Children.Add(ActionButton("ارسال محلی · LocalSend", "\uE8EA", PhoneWindow.Pick));
        quick.Children.Add(ActionButton("دریافت از گوشی", "\uE896", PhoneWindow.Receive));
        quick.Children.Add(ActionButton("دستور کار خودکار", "\uE8FD", () => Navigate("files.flows")));
        quick.Children.Add(ActionButton("کاور ویدیو", "\uE8B2", VideoCoverWindow.Pick));
        quick.Children.Add(ActionButton("زیرنویس خودکار", "\uE720", AutoSubtitleWindow.Pick));
        quick.Children.Add(ActionButton("واترمارک", "\uE91B", () => Navigate("files.media")));
        quick.Children.Add(ActionButton("مرتب‌سازی Downloads", "\uE8CB", _actions.OrganizeDownloadsNow));
        quick.Children.Add(ActionButton("پنل سریع", "\uE945", QuickPanel.Open));
        root.Children.Add(quick);

        var cards = new UniformGrid { Columns = 3 };
        cards.SizeChanged += (_, e) => cards.Columns = e.NewSize.Width < 720 ? 2 : 3;

        cards.Children.Add(FeatureCard("", "پیش‌نمایش کنار موس", "ویدیو، تصویر، سند و کارت شیشه‌ای پوشه",
            s.HoverPreviewEnabled, v => SettingsService.Update(x => x.HoverPreviewEnabled = v), "files.preview"));
        cards.Children.Add(FeatureCard("", "منوی دایره‌ای", "Ctrl + کشیدن یا " + GlobalHotkeyService.FormatShortcut(s.DonutShortcutModifiers, s.DonutShortcutKey),
            s.DonutEnabled, v => SettingsService.Update(x => x.DonutEnabled = v), "files.donut"));
        cards.Children.Add(FeatureCard("", "محیط دسکتاپ", "نوار بالا، داک، جستجوی سریع و ویجت‌ها",
            d.Enabled, v => { var c = DesktopSettingsStore.Current.Clone(); c.Enabled = v; DesktopSettingsStore.Save(c); }, "desktop.home"));
        cards.Children.Add(FeatureCard("", "ضبط صفحه", RecorderStatus(), null, null, "capture.recorder"));
        cards.Children.Add(FeatureCard("", "استودیو پوشه", "آیکون دلخواه و قفل AES-256 برای پوشه‌ها", null, null, "folders.studio"));
        bool autoReady = Directory.Exists(s.AutoOrganizeFolder);
        cards.Children.Add(FeatureCard("", "مرتب‌سازی خودکار", autoReady ? "پوشه: " + Path.GetFileName(s.AutoOrganizeFolder.TrimEnd('\\')) : "اول یک پوشه انتخاب کن",
            autoReady ? s.AutoOrganizeEnabled : null, autoReady ? v => SettingsService.Update(x => x.AutoOrganizeEnabled = v) : null, "files.organize"));
        cards.Children.Add(FeatureCard("\uEB9F", "پس‌زمینه", "عکس، رنگ، اسلایدشو و پس‌زمینهٔ زنده", null, null, "desktop.background"));
        cards.Children.Add(FeatureCard("", "به‌روزرسانی", UpdateStatus(), null, null, "settings"));
        cards.Children.Add(FeatureCard("\uE91B", "واترمارک حرفه‌ای", MediaActions.IsWatermarkConfigured ? "آماده · جابه‌جایی با موس" : "متن یا لوگو را تنظیم کنید", null, null, "files.media"));
        cards.Children.Add(FeatureCard("\uE768", "آموزش تصویری", "قدم‌به‌قدم با تصویر و «امتحانش کن»", null, null, "help"));
        root.Children.Add(cards);
        return root;
    }

    private static string RecorderStatus() => RecorderFeature.State switch
    {
        RecorderState.Recording => "در حال ضبط…",
        RecorderState.Paused => "مکث",
        RecorderState.Finalizing => "در حال ذخیره…",
        _ => "آماده · Ctrl+Alt+R"
    };

    private static string UpdateStatus()
    {
        var latest = UpdateService.Latest;
        string current = UpdateService.CurrentVersion.ToString(3).ToPersianDigits();
        return latest != null && latest.Version > UpdateService.CurrentVersion
            ? $"نسخه {latest.Version.ToString(3).ToPersianDigits()} آماده نصب است"
            : $"نسخه فعلی {current}";
    }

    private UIElement FeatureCard(string glyph, string title, string status, bool? on, Action<bool>? toggle, string pageId)
    {
        var border = new Border { Cursor = Cursors.Hand, MinHeight = 118 };
        TryStyle(border, "HubCard");
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition());

        var top = new DockPanel();
        var icon = new Border { Width = 38, Height = 38, CornerRadius = new CornerRadius(10) };
        icon.SetResourceReference(Border.BackgroundProperty, "AccentSoftBrush");
        var ig = new TextBlock { Text = glyph, FontFamily = new FontFamily(IconFont), FontSize = 17, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        ig.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
        icon.Child = ig;
        top.Children.Add(icon);
        if (on.HasValue && toggle != null)
        {
            var sw = new CheckBox { IsChecked = on, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right, ToolTip = "روشن / خاموش", Margin = new Thickness(0) };
            var stateText = new TextBlock { Text = on.Value ? "روشن" : "خاموش", FontSize = 12 };
            stateText.SetResourceReference(TextBlock.ForegroundProperty, on.Value ? "SuccessBrush" : "MutedBrush");
            sw.Content = stateText;
            sw.Click += (_, e) =>
            {
                bool v = sw.IsChecked == true;
                toggle(v);
                stateText.Text = v ? "روشن" : "خاموش";
                stateText.SetResourceReference(TextBlock.ForegroundProperty, v ? "SuccessBrush" : "MutedBrush");
                e.Handled = true;
            };
            sw.PreviewMouseLeftButtonUp += (_, e) => e.Handled = false;
            top.Children.Add(sw);
        }
        grid.Children.Add(top);

        var t = new TextBlock { Text = title, FontSize = 16, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 12, 0, 2), TextTrimming = TextTrimming.CharacterEllipsis };
        Grid.SetRow(t, 1);
        grid.Children.Add(t);
        var st = Muted(status);
        st.Margin = new Thickness(0);
        Grid.SetRow(st, 2);
        grid.Children.Add(st);
        border.Child = grid;
        border.MouseLeftButtonUp += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject src && FindParent<CheckBox>(src) != null) return;
            Navigate(pageId);
        };
        return border;
    }

    // ================================================================== helpers

    private static T? FindParent<T>(DependencyObject? d) where T : DependencyObject
    {
        while (d != null && d is not T) d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        return d as T;
    }

    private static StackPanel Stack(params FrameworkElement?[] parts)
    {
        var s = new StackPanel();
        foreach (var p in parts) if (p != null && p.Parent == null) s.Children.Add(p);
        return s;
    }

    private static FrameworkElement Empty() => Muted("این بخش در دسترس نیست.");

    private static TextBlock Muted(string text)
    {
        var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 12.5, LineHeight = 20, Margin = new Thickness(0, 2, 0, 2) };
        t.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        return t;
    }

    private static Border HubCardPanel(out StackPanel body, string title, string? subtitle = null)
    {
        body = new StackPanel();
        var t = new TextBlock { Text = title, FontSize = 16, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) };
        t.SetResourceReference(TextBlock.ForegroundProperty, "GoldBrush");
        body.Children.Add(t);
        if (subtitle != null) body.Children.Add(Muted(subtitle));
        var b = new Border { Child = body };
        TryStyle(b, "Card");
        return b;
    }

    private static Button ActionButton(string text, string glyph, Action? click, string? style = null)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(new TextBlock { Text = glyph, FontFamily = new FontFamily(IconFont), FontSize = 14, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        row.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        var b = new Button { Content = row, Padding = new Thickness(14, 8, 14, 8), Margin = new Thickness(0, 0, 8, 8), IsEnabled = click != null };
        if (style != null) TryStyle(b, style);
        b.Click += (_, _) =>
        {
            try { click?.Invoke(); }
            catch (Exception ex) { AppLog.Error("Hub action failed", ex); }
        };
        return b;
    }

    private static Button IconButton(string glyph, string tip)
    {
        var b = new Button { Content = glyph, ToolTip = tip, VerticalAlignment = VerticalAlignment.Center };
        TryStyle(b, "HubIconButton");
        return b;
    }

    private static void TryStyle(FrameworkElement e, string key)
    {
        // Resource reference (not a one-time lookup) so the style resolves even if theme dictionaries load later or are swapped.
        e.SetResourceReference(FrameworkElement.StyleProperty, key);
    }

    // ================================================================== lifetime

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (_folderStudio != null && !_folderStudio.TryReleaseHosted()) { e.Cancel = true; return; }
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        try { _dashboard?.ReleaseHosted(); } catch { }
        try { _recorder?.ReleaseHosted(); } catch { }
        try { _desktopView?.Release(); } catch { }
        _host.Content = null;
        _cache.Clear();
        base.OnClosed(e);
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    private void ApplyDarkTitleBar()
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            int on = SettingsService.Current.ThemeId == "Ivory" ? 0 : 1;
            if (DwmSetWindowAttribute(hwnd, 20, ref on, sizeof(int)) != 0) DwmSetWindowAttribute(hwnd, 19, ref on, sizeof(int));
            int round = 2; // DWMWCP_ROUND (Windows 11; ignored elsewhere)
            DwmSetWindowAttribute(hwnd, 33, ref round, sizeof(int));
        }
        catch { }
    }
}

internal static class HubText
{
    public static string ToPersianDigits(this string s)
    {
        var chars = s.ToCharArray();
        for (int i = 0; i < chars.Length; i++)
            if (chars[i] >= '0' && chars[i] <= '9') chars[i] = (char)('۰' + (chars[i] - '0'));
        return new string(chars);
    }
}
