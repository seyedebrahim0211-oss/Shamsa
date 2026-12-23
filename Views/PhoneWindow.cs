using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using QRCoder;
using Shamsa.Services;
using Shamsa.Services.Transfer;

namespace Shamsa.Views;

/// <summary>
/// «انتقال نزدیک»: LocalSend-style send/receive between this PC and phones on the same Wi-Fi.
/// Phones with the LocalSend app see the PC by name; any other phone can use the QR page in its browser.
/// </summary>
internal sealed class PhoneWindow : Window
{
    static PhoneWindow? _instance;

    static readonly FontFamily Icons = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    static readonly Brush Glass = ToolUi.Frozen("#B313213D");
    static readonly Brush GlassHi = ToolUi.Frozen("#CC1B2D52");
    static readonly Brush Line = ToolUi.Frozen("#552A3F66");
    static readonly Brush Dim = ToolUi.Frozen("#C2050A14");

    readonly Grid _pages = new();
    readonly Grid _overlay = new() { Visibility = Visibility.Collapsed };
    readonly Border _overlayCard = new();
    readonly List<(Border Item, FrameworkElement Page)> _nav = [];
    readonly List<SendEntry> _selection = [];
    readonly WrapPanel _chips = new();
    readonly TextBlock _selectionSummary = ToolUi.Label("", 13, ToolUi.Muted);
    readonly WrapPanel _devices = new();
    readonly FrameworkElement _devicesEmpty;
    readonly TextBlock _alias = ToolUi.Label("", 26, ToolUi.Text, FontWeights.Bold);
    readonly TextBlock _address = ToolUi.Label("", 13, ToolUi.Muted);
    readonly TextBlock _statusText = ToolUi.Label("در حال آماده‌سازی…", 13, ToolUi.Text);
    readonly Ellipse _statusDot = new() { Width = 9, Height = 9, Fill = ToolUi.Gold };
    readonly Image _qr = new() { Width = 132, Height = 132 };
    readonly TextBlock _link = ToolUi.Label("", 11.5, ToolUi.Muted);
    readonly TextBlock _folderText = ToolUi.Label("", 12.5, ToolUi.Text);
    readonly Border _firewallBanner = new() { Visibility = Visibility.Collapsed };
    readonly TextBlock _scanState = ToolUi.Label("", 12, ToolUi.Muted);
    readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(250) };
    TransferNode? _node;
    bool _acquired;
    TaskCompletionSource<string?>? _pendingAsk;
    Action? _onTick;
    bool _closed;
    CancellationTokenSource? _scan;
    UIElement? _askCard;
    (TransferSession Session, Peer Peer, List<SendEntry> Entries)? _outgoing;
    TransferSession? _incoming;
    readonly HashSet<TransferSession> _seen = []; // transfers whose result has been on the screen
    readonly List<UIElement> _texts = [];         // received messages that have not been closed yet
    readonly StackPanel _trusted = new();
    readonly StackPanel _recent = new();
    readonly Border _recentCard = new() { Visibility = Visibility.Collapsed };
    readonly TextBlock _shortcutHint = ToolUi.Label("", 12, ToolUi.Muted);
    readonly StackPanel _shortcut = new();
    bool _sent; // the selection has reached a device: new files start a new selection
    bool _starting;

    sealed record SendEntry(string Path, string Name, long Size, string? Text = null);

    public static void Open(string[] paths)
    {
        if (_instance == null) { _instance = new PhoneWindow(paths); _instance.BringToFront(); return; }
        _instance.BringToFront();
        if (paths.Length > 0) { _instance.AddPaths(paths); _instance.Go(1); }
    }

    /// <summary>Straight to the receive page, wherever the window was.</summary>
    public static void Receive()
    {
        Open([]);
        _instance?.Go(0);
    }

    /// <summary>The shortcut: brings the receive page up, and puts it away when it is already in front.</summary>
    public static void ToggleReceive()
    {
        if (_instance is { IsActive: true } w && w.WindowState != WindowState.Minimized && w._overlay.Visibility != Visibility.Visible
            && w._nav[0].Page.Visibility == Visibility.Visible) w.WindowState = WindowState.Minimized; // minimised, not closed: phones still see this PC
        else Receive();
    }

    public static void Pick()
    {
        var open = new Microsoft.Win32.OpenFileDialog { Multiselect = true, Title = "انتخاب فایل برای ارسال به گوشی" };
        if (open.ShowDialog() == true) Open(open.FileNames);
    }

    PhoneWindow(string[] paths)
    {
        Title = "انتقال نزدیک — نگارخانه";
        Width = 1000; Height = 690; MinWidth = 820; MinHeight = 600;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ToolUi.Style(this);
        AllowDrop = true;

        var root = new Grid();
        root.Background = new LinearGradientBrush(Color.FromRgb(9, 17, 34), Color.FromRgb(14, 30, 58), 60);
        root.Children.Add(Glow(Color.FromArgb(70, 20, 184, 166), 520, HorizontalAlignment.Left, VerticalAlignment.Top, new Thickness(-160, -200, 0, 0)));
        root.Children.Add(Glow(Color.FromArgb(40, 229, 184, 91), 460, HorizontalAlignment.Right, VerticalAlignment.Bottom, new Thickness(0, 0, -140, -180)));

        var layout = new Grid();
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });
        layout.ColumnDefinitions.Add(new ColumnDefinition());
        root.Children.Add(layout);

        _devicesEmpty = BuildDevicesEmpty();
        var receive = BuildReceive();
        var send = BuildSend();
        var settings = BuildSettings();
        foreach (var p in new[] { receive, send, settings }) { p.Visibility = Visibility.Collapsed; _pages.Children.Add(p); }

        var rail = BuildRail([("دریافت", "\uE896", receive), ("ارسال", "\uE724", send), ("تنظیمات", "\uE713", settings)]);
        layout.Children.Add(rail);

        var content = new DockPanel { Margin = new Thickness(26, 20, 26, 20) };
        BuildFirewallBanner();
        DockPanel.SetDock(_firewallBanner, Dock.Top);
        content.Children.Add(_firewallBanner);
        content.Children.Add(_pages);
        Grid.SetColumn(content, 1);
        layout.Children.Add(content);

        _overlay.Background = Dim;
        _overlayCard.HorizontalAlignment = HorizontalAlignment.Center;
        _overlayCard.VerticalAlignment = VerticalAlignment.Center;
        _overlay.Children.Add(_overlayCard);
        root.Children.Add(_overlay);
        Content = root;

        AddPaths(paths);
        Go(paths.Length > 0 ? 1 : 0);

        Drop += (_, e) => { if (!_draggingOut && e.Data.GetData(DataFormats.FileDrop) is string[] dropped) { AddPaths(dropped); Go(1); } };
        DragOver += (_, e) => { e.Effects = !_draggingOut && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; };
        _tick.Tick += (_, _) => _onTick?.Invoke();
        Loaded += async (_, _) => await StartAsync();
        Closing += (_, e) =>
        {
            bool busy = _outgoing is { Session.Finished: false } || (_node?.Receiver.Active is { Finished: false } && !TransferSettings.Current.AlwaysOn);
            if (busy && MessageBox.Show(this, "یک انتقال هنوز تمام نشده است. پنجره بسته و انتقال متوقف شود؟", "انتقال نزدیک", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                e.Cancel = true;
        };
        Closed += (_, _) => Shutdown();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || _overlay.Visibility != Visibility.Visible) return;
            if (ReferenceEquals(_overlayCard.Child, _askCard) && _pendingAsk is { Task.IsCompleted: false }) return; // needs an answer
            if (_onTick != null && (_incoming is { Finished: false } || _outgoing is { Session.Finished: false })) return;
            e.Handled = true;
            if (_overlayCard.Child is { } shown) _texts.Remove(shown);
            HideOverlay();
        };
        NetworkChange.NetworkAddressChanged += OnNetworkChanged;
        ReceiveHistory.Changed += OnHistoryChanged;
        HotkeyRegistry.Changed += RenderShortcutHint;
        RenderRecent();
        RenderShortcutHint();
        IsVisibleChanged += (_, _) => { if (IsVisible) RenderRecent(); };
        Activated += (_, _) => RenderRecent(); // files may have been moved or deleted meanwhile
    }

    // ================================================================== lifecycle

    async Task StartAsync()
    {
        if (_starting || _node != null || _closed) return;
        _starting = true;
        SetStatus(true, "در حال آماده‌سازی…");
        _statusDot.Fill = ToolUi.Gold;
        TransferHub.Ask = AskAsync;
        TransferHub.ShowText = ShowText;
        try
        {
            var node = await TransferHub.AcquireAsync();
            if (_closed) { TransferHub.Release(); return; }
            _acquired = true;
            _node = node;
            _node.PeersChanged += OnPeersChanged;
            _node.Receiver.SessionStarted += OnIncomingStarted;
            _node.WebFiles = _selection.Where(s => s.Text == null).Select(s => s.Path).ToArray();
            RefreshIdentity();
            RenderDevices();
            _node.Refresh();
            // Something from a trusted device may already be on its way.
            if (_node.Receiver.Active is { Finished: false } running) OnIncomingStarted(running);
            _ = AutoScanAsync();
            _ = Task.Run(() => !TransferFirewall.RuleExists()).ContinueWith(t =>
            {
                if (t.Result && !_closed) Dispatcher.BeginInvoke(() => _firewallBanner.Visibility = Visibility.Visible);
            }, TaskScheduler.Default);
        }
        catch (Exception ex)
        {
            AppLog.Warn("Transfer window start: " + ex);
            SetStatus(false, "راه‌اندازی انتقال ممکن نشد: " + ex.Message);
            _scanState.Text = "سرویس انتقال بالا نیامد؛ «تازه‌سازی» را بزنید";
        }
        finally { _starting = false; }
    }

    /// <summary>Many routers and hotspots drop multicast: when nobody has shown up after a moment, ask every address.</summary>
    async Task AutoScanAsync()
    {
        await Task.Delay(4000);
        if (!_closed && _scan == null && _node is { Peers.Count: 0 }) await ScanAsync();
    }

    /// <summary>Looks for devices again, or starts the service when it did not come up.</summary>
    async Task RefreshAsync()
    {
        if (_node == null) { await StartAsync(); return; }
        _node.Refresh();
        _scanState.Text = "در حال بررسی…";
        await Task.Delay(3500);
        if (_closed || _scanState.Text != "در حال بررسی…") return;
        _scanState.Text = "";
        if (_node is { Peers.Count: 0 }) await ScanAsync();
    }

    /// <summary>For networks that hide devices from each other's lists: the user types the address shown on the phone.</summary>
    async Task ConnectByAddressAsync()
    {
        if (_node == null) { Toast("سرویس انتقال هنوز آماده نیست."); return; }
        if (InputDialog.Ask("اتصال با نشانی IP", "نشانی IP گوشی را بنویسید (در برنامهٔ روی گوشی دیده می‌شود)، مثل 192.168.1.20:") is not { Length: > 0 } typed) return;
        var latin = new string(typed.Trim().Select(c => c is >= '۰' and <= '۹' ? (char)('0' + (c - '۰')) : c is >= '٠' and <= '٩' ? (char)('0' + (c - '٠')) : c is '٫' ? '.' : c).ToArray());
        if (latin.Count(c => c == '.') != 3 || !IPAddress.TryParse(latin, out var address) || !TransferProtocol.Trusted(address))
        {
            Toast("این نشانی مربوط به شبکهٔ خانگی نیست");
            return;
        }
        _scanState.Text = "در حال اتصال…";
        bool found = await _node.ProbeAsync(address, timeoutMs: 5000);
        _scanState.Text = "";
        if (!_closed) Toast(found ? "دستگاه پیدا شد" : "دستگاهی در این نشانی پاسخ نداد؛ برنامهٔ گوشی باید باز باشد");
    }

    void Shutdown()
    {
        _closed = true;
        _instance = null;
        _tick.Stop();
        _scan?.Cancel();
        NetworkChange.NetworkAddressChanged -= OnNetworkChanged;
        ReceiveHistory.Changed -= OnHistoryChanged;
        HotkeyRegistry.Changed -= RenderShortcutHint;
        TransferShortcut.Choosing = false;
        if (TransferHub.Ask == AskAsync) TransferHub.Ask = null;
        if (TransferHub.ShowText == ShowText) TransferHub.ShowText = null;
        _pendingAsk?.TrySetResult(null);
        _outgoing?.Session.Cancel.Cancel();
        if (_node != null)
        {
            _node.PeersChanged -= OnPeersChanged;
            _node.Receiver.SessionStarted -= OnIncomingStarted;
            _node.WebFiles = [];
        }
        if (_acquired) TransferHub.Release();
    }

    void OnNetworkChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(() => { if (!_closed) RefreshIdentity(); });
    void OnHistoryChanged() => Dispatcher.BeginInvoke(() => { if (!_closed) RenderRecent(); });
    void OnPeersChanged() => Dispatcher.BeginInvoke(RenderDevices);
    void OnIncomingStarted(TransferSession s) => Dispatcher.BeginInvoke(() =>
    {
        if (_closed || _incoming == s) return;
        _incoming = s;
        if (_pendingAsk is not { Task.IsCompleted: false }) ShowProgress(s, null);
    });

    void RefreshIdentity()
    {
        _alias.Text = TransferSettings.Current.Alias;
        _folderText.Text = TransferSettings.Current.SaveFolder;
        var ip = PhoneSession.Addresses().FirstOrDefault();
        if (_node == null) return;
        if (ip == null)
        {
            SetStatus(false, "به وای‌فای یا شبکهٔ خانگی وصل نیستید");
            _address.Text = "";
            _qr.Source = null; _link.Text = "";
            return;
        }
        _address.Text = $"{ip}  ·  #{ip.GetAddressBytes()[3]}";
        SetStatus(true, "آمادهٔ دریافت — در LocalSend گوشی همین نام را لمس کنید");
        var link = _node.WebLink(ip)!;
        _link.Text = FileKinds.Ltr(link);
        _qr.Source = Qr(link);
    }

    void SetStatus(bool ok, string text)
    {
        _statusText.Text = text;
        _statusDot.Fill = ok ? ToolUi.Success : ToolUi.Danger;
    }

    // ================================================================== rail + navigation

    FrameworkElement BuildRail((string Text, string Glyph, FrameworkElement Page)[] items)
    {
        var stack = new StackPanel { Margin = new Thickness(0, 18, 0, 0) };
        var logo = new Border
        {
            Width = 52, Height = 52, CornerRadius = new CornerRadius(17), Margin = new Thickness(0, 0, 0, 26),
            Background = new LinearGradientBrush(Color.FromRgb(20, 184, 166), Color.FromRgb(14, 116, 144), 45),
            Child = Glyph("\uE8EA", 24, Brushes.White),
            Effect = new System.Windows.Media.Effects.DropShadowEffect { Color = Color.FromRgb(20, 184, 166), BlurRadius = 22, ShadowDepth = 0, Opacity = 0.55 }
        };
        stack.Children.Add(logo);
        for (int i = 0; i < items.Length; i++)
        {
            int index = i;
            var inner = new StackPanel();
            inner.Children.Add(Glyph(items[i].Glyph, 20, ToolUi.Text));
            var label = ToolUi.Label(items[i].Text, 12, ToolUi.Text);
            label.HorizontalAlignment = HorizontalAlignment.Center;
            label.Margin = new Thickness(0, 5, 0, 0);
            inner.Children.Add(label);
            var item = new Border
            {
                Width = 74, Padding = new Thickness(0, 10, 0, 9), Margin = new Thickness(0, 0, 0, 8),
                CornerRadius = new CornerRadius(16), Cursor = Cursors.Hand, Background = Brushes.Transparent, Child = inner
            };
            item.MouseLeftButtonUp += (_, _) => Go(index);
            item.MouseEnter += (_, _) => { if (item.Tag is not true) item.Background = ToolUi.Frozen("#331B2D52"); };
            item.MouseLeave += (_, _) => { if (item.Tag is not true) item.Background = Brushes.Transparent; };
            _nav.Add((item, items[i].Page));
            stack.Children.Add(item);
        }
        return new Border
        {
            Background = ToolUi.Frozen("#800B1426"), BorderBrush = Line, BorderThickness = new Thickness(0, 0, 1, 0),
            Child = stack
        };
    }

    void Go(int index)
    {
        for (int i = 0; i < _nav.Count; i++)
        {
            bool on = i == index;
            var (item, page) = _nav[i];
            item.Tag = on;
            item.Background = on ? new LinearGradientBrush(Color.FromArgb(230, 20, 184, 166), Color.FromArgb(230, 13, 148, 136), 90) : Brushes.Transparent;
            if (on && page.Visibility != Visibility.Visible)
            {
                page.Visibility = Visibility.Visible;
                Appear(page, 10);
            }
            else if (!on) page.Visibility = Visibility.Collapsed;
        }
    }

    // ================================================================== receive page

    FrameworkElement BuildReceive()
    {
        var page = new DockPanel();

        var bottom = new Grid { Margin = new Thickness(0, 18, 0, 0) };
        bottom.ColumnDefinitions.Add(new ColumnDefinition());
        bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        bottom.ColumnDefinitions.Add(new ColumnDefinition());

        var steps = new StackPanel();
        steps.Children.Add(CardTitle("\uE8EA", "با اپ نگارخانه یا LocalSend"));
        foreach (var (n, t) in new[] { ("۱", "اپ نگارخانه (اندروید) یا LocalSend (اندروید و آیفون) را روی گوشی باز کنید."), ("۲", "فایل‌ها را انتخاب کنید و «ارسال» را بزنید."), ("۳", "نام این رایانه را از «دستگاه‌های نزدیک» لمس کنید.") })
            steps.Children.Add(Step(n, t));
        var get = Ghost("دریافت اپ LocalSend", (_, _) => ShellActions.OpenPath("https://localsend.org/fa/download"));
        var app = Ghost("اپ نگارخانه برای اندروید", async (_, _) => await ShowAndroidAppAsync());
        var gets = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 10, 0, 0) };
        gets.Children.Add(app);
        gets.Children.Add(get);
        steps.Children.Add(gets);
        var stepsCard = Card(steps);
        bottom.Children.Add(stepsCard);

        var web = new Grid();
        web.ColumnDefinitions.Add(new ColumnDefinition());
        web.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var webText = new StackPanel { Margin = new Thickness(0, 0, 0, 0) };
        webText.Children.Add(CardTitle("\uE774", "بدون نصب برنامه"));
        webText.Children.Add(ToolUi.Label("دوربین گوشی را روی کد بگیرید. در مرورگر می‌توانید فایل بفرستید یا فایل‌های انتخاب‌شده را دانلود کنید.", 12.5, ToolUi.Muted));
        _link.Margin = new Thickness(0, 8, 0, 0);
        _link.FlowDirection = FlowDirection.LeftToRight;
        _link.TextAlignment = TextAlignment.Right;
        webText.Children.Add(_link);
        var copy = Ghost("کپی لینک", (_, _) => { if (_node?.WebLink() is { } l) ShellActions.TrySetClipboardText(l); });
        copy.HorizontalAlignment = HorizontalAlignment.Left;
        copy.Margin = new Thickness(0, 10, 0, 0);
        webText.Children.Add(copy);
        web.Children.Add(webText);
        var qrFrame = new Border { Background = Brushes.White, CornerRadius = new CornerRadius(14), Padding = new Thickness(7), Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Child = _qr };
        Grid.SetColumn(qrFrame, 1);
        web.Children.Add(qrFrame);
        var webCard = Card(web);
        Grid.SetColumn(webCard, 2);
        bottom.Children.Add(webCard);

        var folder = new DockPanel { Margin = new Thickness(0, 14, 0, 0) };
        var folderIcon = Glyph("\uE8B7", 15, ToolUi.Gold);
        folderIcon.Margin = new Thickness(0, 0, 0, 0);
        var folderLabel = new StackPanel { Orientation = Orientation.Horizontal };
        folderLabel.Children.Add(folderIcon);
        folderLabel.Children.Add(new TextBlock { Text = "  ذخیره در:  ", Foreground = ToolUi.Muted, VerticalAlignment = VerticalAlignment.Center });
        _folderText.VerticalAlignment = VerticalAlignment.Center;
        _folderText.TextTrimming = TextTrimming.CharacterEllipsis;
        _folderText.TextWrapping = TextWrapping.NoWrap;
        folderLabel.Children.Add(_folderText);
        var folderButtons = new StackPanel { Orientation = Orientation.Horizontal };
        folderButtons.Children.Add(Ghost("باز کردن", (_, _) => { Directory.CreateDirectory(TransferSettings.Current.SaveFolder); ShellActions.OpenPath(TransferSettings.Current.SaveFolder); }));
        folderButtons.Children.Add(Ghost("تغییر پوشه", (_, _) => ChangeFolder()));
        DockPanel.SetDock(folderButtons, Dock.Right);
        folder.Children.Add(folderButtons);
        folder.Children.Add(folderLabel);

        var bottomStack = new StackPanel();
        bottomStack.Children.Add(bottom);
        bottomStack.Children.Add(folder);
        DockPanel.SetDock(bottomStack, Dock.Bottom);
        page.Children.Add(bottomStack);

        var hero = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        hero.Children.Add(Radar(190, "\uE977", 40));
        _alias.HorizontalAlignment = HorizontalAlignment.Center;
        _alias.Margin = new Thickness(0, 10, 0, 2);
        hero.Children.Add(_alias);
        _address.HorizontalAlignment = HorizontalAlignment.Center;
        _address.FlowDirection = FlowDirection.LeftToRight;
        hero.Children.Add(_address);
        var pill = new StackPanel { Orientation = Orientation.Horizontal };
        _statusDot.Margin = new Thickness(0, 0, 9, 0);
        _statusDot.VerticalAlignment = VerticalAlignment.Center;
        pill.Children.Add(_statusDot);
        pill.Children.Add(_statusText);
        hero.Children.Add(new Border
        {
            Background = Glass, BorderBrush = Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(99),
            Padding = new Thickness(16, 7, 16, 7), Margin = new Thickness(0, 12, 0, 0), HorizontalAlignment = HorizontalAlignment.Center, Child = pill
        });
        _shortcutHint.HorizontalAlignment = HorizontalAlignment.Center;
        _shortcutHint.Margin = new Thickness(0, 8, 0, 0);
        hero.Children.Add(_shortcutHint);

        var middle = new Grid();
        middle.ColumnDefinitions.Add(new ColumnDefinition());
        middle.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        middle.Children.Add(hero);
        BuildRecent();
        Grid.SetColumn(_recentCard, 1);
        middle.Children.Add(_recentCard);
        page.Children.Add(middle);
        return page;
    }

    // ---- what arrived lately

    void BuildRecent()
    {
        var clear = Ghost("پاک کردن فهرست", (_, _) => ReceiveHistory.Clear());
        clear.Padding = new Thickness(10, 3, 10, 3);
        clear.FontSize = 11.5;
        clear.ToolTip = "فقط این فهرست پاک می‌شود؛ خود فایل‌ها می‌مانند.";
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        DockPanel.SetDock(clear, Dock.Right);
        head.Children.Add(clear);
        head.Children.Add(CardTitle("\uE81C", "آخرین دریافت‌ها"));
        var body = new DockPanel();
        DockPanel.SetDock(head, Dock.Top);
        body.Children.Add(head);
        body.Children.Add(new ScrollViewer { Content = _recent, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        _recentCard.Width = 400;
        _recentCard.Background = Glass; _recentCard.BorderBrush = Line; _recentCard.BorderThickness = new Thickness(1);
        _recentCard.CornerRadius = new CornerRadius(20);
        _recentCard.Padding = new Thickness(16, 14, 12, 12);
        _recentCard.Margin = new Thickness(18, 0, 0, 0);
        _recentCard.Child = body;
    }

    void RenderRecent()
    {
        var files = ReceiveHistory.All;
        _recentCard.Visibility = files.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        _recent.Children.Clear();
        foreach (var f in files.Take(30)) _recent.Children.Add(RecentRow(f));
    }

    FrameworkElement RecentRow(ReceivedFile file)
    {
        bool here = File.Exists(file.Path);
        string name = System.IO.Path.GetFileName(file.Path);
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var picture = new Border { Width = 38, Height = 38, CornerRadius = new CornerRadius(10), Background = ToolUi.SurfaceHi, Margin = new Thickness(0, 0, 10, 0), Child = Glyph(KindGlyph(name), 17, ToolUi.AccentHi) };
        if (here && TransferProtocol.MimeOf(name) is var mime && (mime.StartsWith("image/") || mime.StartsWith("video/"))) _ = ThumbnailAsync(picture, file.Path);
        g.Children.Add(picture);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = name, Foreground = ToolUi.Text, FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis });
        text.Children.Add(new TextBlock
        {
            Text = here ? $"{TransferProtocol.Size(file.Size)}  ·  {file.From}  ·  {Ago(DateTime.UtcNow - file.AtUtc)}" : "جابه‌جا یا حذف شده است",
            Foreground = ToolUi.Muted, FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis
        });
        Grid.SetColumn(text, 1);
        g.Children.Add(text);
        var row = new Border { Child = g, Padding = new Thickness(8, 6, 6, 6), CornerRadius = new CornerRadius(12), Background = Brushes.Transparent, Opacity = here ? 1 : 0.55, ToolTip = file.Path };
        if (!here) return row;

        var tools = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
        tools.Children.Add(IconButton("\uE8C8", "کپی «" + name + "» برای چسباندن", () => Toast(ShellActions.TrySetClipboardFiles([file.Path]) ? "کپی شد؛ با Ctrl+V بچسبانید" : "کپی نشد؛ دوباره بزنید")));
        tools.Children.Add(IconButton("\uE838", "نمایش «" + name + "» در پوشه", () => ShellActions.RevealInExplorer(file.Path)));
        Grid.SetColumn(tools, 2);
        g.Children.Add(tools);
        row.Cursor = Cursors.Hand;
        row.ToolTip = "دوبار کلیک: باز کردن  ·  کشیدن: بردن به برنامهٔ دیگر\n" + file.Path;
        row.MouseEnter += (_, _) => row.Background = GlassHi;
        row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
        Point? down = null;
        row.MouseLeftButtonDown += (_, e) =>
        {
            down = e.GetPosition(row);
            if (e.ClickCount == 2) { down = null; OpenReceived(file.Path); }
        };
        row.MouseLeftButtonUp += (_, _) => down = null;
        row.MouseMove += (_, e) =>
        {
            if (down is not { } from || e.LeftButton != MouseButtonState.Pressed) return;
            var d = e.GetPosition(row) - from;
            if (Math.Abs(d.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(d.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            down = null;
            _draggingOut = true;
            try { DragDrop.DoDragDrop(row, new DataObject(DataFormats.FileDrop, new[] { file.Path }), DragDropEffects.Copy); }
            catch (System.Runtime.InteropServices.COMException ex) { AppLog.Warn("Dragging a received file: " + ex.Message); }
            finally { _draggingOut = false; }
        };
        return row;
    }

    bool _draggingOut; // a file from the list that is let go over this window is not a file to send

    static async Task ThumbnailAsync(Border target, string path)
    {
        var image = await Task.Run(() => ShellThumbnailService.TryGetShellImage(path, 76, thumbnailOnly: true));
        if (image != null) { target.Background = new ImageBrush(image) { Stretch = Stretch.UniformToFill }; target.Child = null; }
    }

    /// <summary>Opens a received file; a program is only shown in its folder.</summary>
    void OpenReceived(string path)
    {
        if (ReceiveHistory.SafeToOpen(path)) { ShellActions.OpenPath(path); return; }
        ShellActions.RevealInExplorer(path);
        Toast("این فایل می‌تواند برنامه اجرا کند؛ اگر به فرستنده مطمئن هستید از پوشه بازش کنید");
    }

    internal static string Ago(TimeSpan t) =>
        t.TotalMinutes < 1 ? "همین حالا" :
        t.TotalHours < 1 ? TransferProtocol.Fa((long)t.TotalMinutes) + " دقیقه پیش" :
        t.TotalDays < 1 ? TransferProtocol.Fa((long)t.TotalHours) + " ساعت پیش" :
        TransferProtocol.Fa((long)t.TotalDays) + " روز پیش";

    static Button IconButton(string glyph, string name, Action click)
    {
        var b = Ghost("", (_, _) => click());
        b.Content = Glyph(glyph, 13, ToolUi.Text);
        b.Padding = new Thickness(8, 6, 8, 6);
        b.Margin = new Thickness(4, 0, 0, 0);
        b.ToolTip = name;
        System.Windows.Automation.AutomationProperties.SetName(b, name);
        return b;
    }

    void RenderShortcutHint() => _shortcutHint.Text = TransferShortcut.Text is { } keys
        ? $"از هر جای ویندوز با {FileKinds.Ltr(keys)} همین صفحه باز می‌شود"
        : "برای باز کردن سریع این صفحه، از «تنظیمات» میانبر بگذارید";

    // ================================================================== send page

    FrameworkElement BuildSend()
    {
        var page = new DockPanel();
        var head = new StackPanel { Margin = new Thickness(0, 0, 0, 14) };
        head.Children.Add(ToolUi.Label("ارسال به گوشی", 24, ToolUi.Text, FontWeights.Bold));
        head.Children.Add(ToolUi.Label("فایل‌ها را انتخاب یا روی این پنجره رها کنید، بعد دستگاه مقصد را بزنید.", 13, ToolUi.Muted));
        DockPanel.SetDock(head, Dock.Top);
        page.Children.Add(head);

        var pick = new Grid { Margin = new Thickness(0, 0, 0, 16) };
        pick.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        pick.ColumnDefinitions.Add(new ColumnDefinition());
        var tiles = new StackPanel { Orientation = Orientation.Horizontal };
        tiles.Children.Add(Tile("\uE8A5", "فایل", PickFiles));
        tiles.Children.Add(Tile("\uE8B7", "پوشه", PickFolder));
        tiles.Children.Add(Tile("\uE8BD", "متن", AddText));
        tiles.Children.Add(Tile("\uE77F", "کلیپ‌بورد", AddClipboard));
        pick.Children.Add(tiles);

        var sel = new DockPanel();
        var selHead = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var clear = Ghost("پاک کردن", (_, _) => { _sent = false; _selection.Clear(); RenderSelection(); });
        clear.Padding = new Thickness(12, 4, 12, 4);
        DockPanel.SetDock(clear, Dock.Right);
        selHead.Children.Add(clear);
        _selectionSummary.VerticalAlignment = VerticalAlignment.Center;
        selHead.Children.Add(_selectionSummary);
        DockPanel.SetDock(selHead, Dock.Top);
        sel.Children.Add(selHead);
        sel.Children.Add(new ScrollViewer { Content = _chips, MaxHeight = 70, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        var selCard = Card(sel, new Thickness(14, 10, 14, 10));
        selCard.Margin = new Thickness(14, 0, 0, 0);
        Grid.SetColumn(selCard, 1);
        pick.Children.Add(selCard);
        DockPanel.SetDock(pick, Dock.Top);
        page.Children.Add(pick);

        var devHead = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        actions.Children.Add(Ghost("تازه‌سازی", (_, _) => _ = RefreshAsync()));
        actions.Children.Add(Ghost("جستجوی کامل", (_, _) => _ = ScanAsync()));
        actions.Children.Add(Ghost("نشانی IP", (_, _) => _ = ConnectByAddressAsync()));
        actions.Children.Add(Ghost("ارسال با QR", (_, _) => ShowQr()));
        DockPanel.SetDock(actions, Dock.Right);
        devHead.Children.Add(actions);
        var title = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        title.Children.Add(ToolUi.Label("دستگاه‌های نزدیک", 16, ToolUi.Text, FontWeights.SemiBold));
        _scanState.Margin = new Thickness(10, 3, 0, 0);
        title.Children.Add(_scanState);
        devHead.Children.Add(title);
        DockPanel.SetDock(devHead, Dock.Top);
        page.Children.Add(devHead);

        var area = new Grid();
        area.Children.Add(new ScrollViewer { Content = _devices, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        area.Children.Add(_devicesEmpty);
        page.Children.Add(area);
        RenderSelection();
        return page;
    }

    FrameworkElement BuildDevicesEmpty()
    {
        var s = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        s.Children.Add(Radar(130, "\uE721", 26));
        var a = ToolUi.Label("در حال جستجوی دستگاه‌ها…", 15, ToolUi.Text, FontWeights.SemiBold);
        a.HorizontalAlignment = HorizontalAlignment.Center;
        a.Margin = new Thickness(0, 6, 0, 2);
        s.Children.Add(a);
        var b = ToolUi.Label("اپ نگارخانه یا LocalSend را روی گوشی باز کنید تا اینجا دیده شود. اگر پیدا نشد «ارسال با QR» بدون نصب برنامه هم کار می‌کند.", 12.5, ToolUi.Muted);
        b.TextAlignment = TextAlignment.Center;
        b.MaxWidth = 420;
        s.Children.Add(b);
        return s;
    }

    void RenderDevices()
    {
        if (_closed) return;
        var peers = _node?.Peers ?? [];
        _devices.Children.Clear();
        foreach (var p in peers) _devices.Children.Add(DeviceCard(p));
        _devicesEmpty.Visibility = peers.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    Border DeviceCard(Peer p)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        var avatar = new Border
        {
            Width = 48, Height = 48, CornerRadius = new CornerRadius(24),
            Background = p.IsMobile ? new LinearGradientBrush(Color.FromRgb(20, 184, 166), Color.FromRgb(14, 116, 144), 45)
                                    : new LinearGradientBrush(Color.FromRgb(229, 184, 91), Color.FromRgb(180, 120, 40), 45),
            Child = Glyph(p.IsMobile ? "\uE8EA" : p.Type == "web" ? "\uE774" : "\uE977", 21, Brushes.White)
        };
        g.Children.Add(avatar);
        var text = new StackPanel { Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        var name = ToolUi.Label(p.Alias, 14.5, ToolUi.Text, FontWeights.SemiBold);
        name.TextWrapping = TextWrapping.NoWrap; name.TextTrimming = TextTrimming.CharacterEllipsis;
        text.Children.Add(name);
        var sub = ToolUi.Label((p.Model is { Length: > 0 } m ? FileKinds.Ltr(m) + "  ·  " : "") + FileKinds.Ltr(p.Tag), 12, ToolUi.Muted);
        sub.TextWrapping = TextWrapping.NoWrap; sub.TextTrimming = TextTrimming.CharacterEllipsis;
        text.Children.Add(sub);
        Grid.SetColumn(text, 1);
        g.Children.Add(text);
        var card = new Border
        {
            Width = 252, Padding = new Thickness(14, 12, 14, 12), Margin = new Thickness(0, 0, 12, 12),
            CornerRadius = new CornerRadius(18), Background = Glass, BorderBrush = Line, BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand, Child = g, ToolTip = $"ارسال به {p.Alias}"
        };
        card.MouseEnter += (_, _) => { card.Background = GlassHi; card.BorderBrush = ToolUi.Accent; };
        card.MouseLeave += (_, _) => { card.Background = Glass; card.BorderBrush = Line; };
        card.MouseLeftButtonUp += async (_, _) => await SendTo(p);
        Appear(card, 6);
        return card;
    }

    async Task ScanAsync()
    {
        if (_node == null) { await StartAsync(); return; }
        _scan?.Cancel();
        var cts = _scan = new CancellationTokenSource();
        try
        {
            _scanState.Text = "جستجو…";
            // A late report must not overwrite the result or the text of a newer search.
            await _node.ScanAsync(new Progress<double>(f => { if (_scan == cts && !cts.IsCancellationRequested) _scanState.Text = "جستجو " + TransferProtocol.Fa((long)(f * 100)) + "٪"; }), cts.Token);
            if (_scan != cts) return;
            cts.Cancel();
            _scanState.Text = _node.Peers.Count == 0 ? "دستگاهی پیدا نشد" : "";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { _scanState.Text = "جستجو انجام نشد"; AppLog.Warn("Scan: " + ex.Message); }
    }

    // ---- selection

    async void AddPaths(IEnumerable<string> paths)
    {
        try
        {
            var list = paths.ToList();
            if (list.Count == 0) return;
            StartNewSelectionAfterSending();
            AddEntries(list.Where(File.Exists).Select(p => Entry(p, System.IO.Path.GetFileName(p))));
            var folders = list.Where(Directory.Exists).ToList();
            if (folders.Count == 0) return;
            _selectionSummary.Text = "در حال خواندن پوشه…";
            var found = await Task.Run(() => folders.SelectMany(ReadFolder).ToList()); // a big or network folder takes a while
            if (_closed) return;
            AddEntries(found);
            if (found.Count == 0) Toast("در این پوشه فایلی نیست");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("Adding files: " + ex.Message);
            RenderSelection();
            Toast("این پوشه خوانده نشد");
        }
    }

    static IEnumerable<SendEntry?> ReadFolder(string folder)
    {
        var parent = System.IO.Path.GetDirectoryName(folder.TrimEnd('\\')) ?? folder;
        return Directory.EnumerateFiles(folder, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true })
            .Take(TransferProtocol.MaxFiles + 1).Select(f => Entry(f, System.IO.Path.GetRelativePath(parent, f).Replace('\\', '/')));
    }

    static SendEntry? Entry(string path, string name)
    {
        try { return new SendEntry(path, name, new FileInfo(path).Length); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    void AddEntries(IEnumerable<SendEntry?> entries)
    {
        var known = _selection.Select(s => s.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var e in entries)
        {
            if (e == null || !known.Add(e.Path)) continue;
            if (_selection.Count >= TransferProtocol.MaxFiles)
            {
                Toast($"در هر بار حداکثر {TransferProtocol.Fa(TransferProtocol.MaxFiles)} فایل فرستاده می‌شود؛ بقیه اضافه نشد");
                break;
            }
            _selection.Add(e);
        }
        RenderSelection();
    }

    /// <summary>Files that have arrived stay selected for a second device, but must not go out again with the next ones.</summary>
    void StartNewSelectionAfterSending()
    {
        if (!_sent) return;
        _sent = false;
        _selection.Clear();
    }

    void RenderSelection()
    {
        _chips.Children.Clear();
        if (_selection.Count == 0)
        {
            _selectionSummary.Text = "هنوز چیزی انتخاب نشده";
            _chips.Children.Add(ToolUi.Label("فایل، پوشه یا متن را اضافه کنید — یا آن‌ها را روی پنجره بکشید.", 12, ToolUi.Muted));
        }
        else
        {
            _selectionSummary.Text = $"{TransferProtocol.Fa(_selection.Count)} مورد  ·  {TransferProtocol.Size(_selection.Sum(s => s.Size))}" + (_sent ? "  ·  ارسال شد ✓" : "");
            foreach (var entry in _selection.Take(40)) _chips.Children.Add(Chip(entry));
            if (_selection.Count > 40) _chips.Children.Add(ToolUi.Label($"و {TransferProtocol.Fa(_selection.Count - 40)} مورد دیگر", 12, ToolUi.Muted));
        }
        if (_node != null) _node.WebFiles = _selection.Where(s => s.Text == null).Select(s => s.Path).ToArray();
    }

    Border Chip(SendEntry entry)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        if (entry.Text == null && ShellIcons.Get(entry.Path) is { } icon)
            row.Children.Add(new Image { Source = icon, Width = 16, Height = 16, Margin = new Thickness(0, 0, 6, 0) });
        else row.Children.Add(Glyph("\uE8BD", 13, ToolUi.AccentHi, new Thickness(0, 0, 6, 0)));
        var name = new TextBlock { Text = entry.Text != null ? "متن: " + Shorten(entry.Text, 24) : System.IO.Path.GetFileName(entry.Name), MaxWidth = 170, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, FontSize = 12 };
        row.Children.Add(name);
        var x = Glyph("\uE711", 9, ToolUi.Muted, new Thickness(8, 0, 0, 0));
        x.Cursor = Cursors.Hand;
        x.MouseLeftButtonUp += (_, _) => { _selection.Remove(entry); RenderSelection(); };
        row.Children.Add(x);
        return new Border { Background = ToolUi.SurfaceHi, CornerRadius = new CornerRadius(99), Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 6, 6), Child = row, ToolTip = entry.Name };
    }

    void PickFiles()
    {
        var open = new Microsoft.Win32.OpenFileDialog { Multiselect = true, Title = "انتخاب فایل" };
        if (open.ShowDialog(this) == true) AddPaths(open.FileNames);
    }

    void PickFolder()
    {
        if (ShellActions.PickFolder(null, this) is { } folder) AddPaths([folder]);
    }

    void AddText()
    {
        if (InputDialog.Ask("ارسال متن", "متن یا لینکی که می‌خواهید روی گوشی ببینید:") is { Length: > 0 } text) AddTextEntry(text);
    }

    void AddClipboard()
    {
        try
        {
            if (Clipboard.ContainsFileDropList()) AddPaths(Clipboard.GetFileDropList().Cast<string>());
            else if (Clipboard.ContainsImage() && Clipboard.GetImage() is { } picture)
            {
                var file = System.IO.Path.Combine(SendFolder(), $"clipboard_{DateTime.Now:yyyyMMdd_HHmmss_fff}.png");
                var png = new PngBitmapEncoder();
                png.Frames.Add(BitmapFrame.Create(picture));
                using (var output = File.Create(file)) png.Save(output);
                AddPaths([file]);
            }
            else if (Clipboard.ContainsText()) AddTextEntry(Clipboard.GetText());
            else Toast("در کلیپ‌بورد فایل، عکس یا متنی نیست");
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            AppLog.Warn("Clipboard for sending: " + ex.Message);
            Toast("کلیپ‌بورد خوانده نشد؛ دوباره کپی کنید");
        }
    }

    static string SendFolder() => Directory.CreateDirectory(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "Negarkhaneh", "send")).FullName;

    void AddTextEntry(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        StartNewSelectionAfterSending();
        var file = System.IO.Path.Combine(SendFolder(), Guid.NewGuid().ToString("N")[..8] + ".txt");
        File.WriteAllText(file, text);
        _selection.Add(new SendEntry(file, "message.txt", new FileInfo(file).Length, text));
        RenderSelection();
    }

    /// <param name="only">What to send instead of the current selection (a second try).</param>
    async Task SendTo(Peer peer, string? pin = null, List<SendEntry>? only = null)
    {
        if (_node == null) { Toast("سرویس انتقال هنوز آماده نیست."); return; }
        if (_outgoing is { Session.Finished: false } running) { ShowProgress(running.Session, running.Peer); return; }
        if (only == null && _selection.Count == 0) { Toast("اول فایل یا متنی انتخاب کنید."); return; }
        peer = _node.Latest(peer);
        // Sizes are read again: a file may have been edited, moved or deleted since it was added.
        var entries = (only ?? _selection).Select(e => Entry(e.Path, e.Name) is { } fresh ? fresh with { Text = e.Text } : null).OfType<SendEntry>().ToList();
        if (_selection.RemoveAll(e => !File.Exists(e.Path)) > 0) RenderSelection();
        if (entries.Count == 0)
        {
            if (only != null) HideOverlay();
            Toast("فایل‌های انتخاب‌شده دیگر سر جایشان نیستند.");
            return;
        }
        var items = entries.Select((e, i) => new TransferItem { Id = "f" + i, Name = e.Name, Size = e.Size, Path = e.Path, Preview = e.Text }).ToList();
        var session = new TransferSession { Incoming = false, PeerAlias = peer.Alias, PeerModel = peer.Model, PeerType = peer.Type, PeerAddress = peer.Address, Items = items };
        _outgoing = (session, peer, entries);
        ShowProgress(session, peer);
        try
        {
            await _node.SendAsync(peer, session, entries.Select(e => (e.Path, e.Name)).ToList(), pin);
            if (session.State == TransferState.Done && !_closed)
            {
                var arrived = entries.Select(e => e.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
                _selection.RemoveAll(e => e.Text != null && arrived.Contains(e.Path));
                _sent = _selection.Count > 0 && (only != null || _selection.All(e => arrived.Contains(e.Path)));
                if (!_sent) _selection.RemoveAll(e => arrived.Contains(e.Path)); // something was added meanwhile: only that is left to send
                RenderSelection();
            }
        }
        catch (TransferNode.PinRequiredException)
        {
            _outgoing = null;
            HideOverlay();
            if (_closed) return;
            if (InputDialog.Ask("رمز ورود", (pin == null ? "" : "رمز درست نبود. ") + $"«{peer.Alias}» برای دریافت رمز (PIN) می‌خواهد:") is { Length: > 0 } code) await SendTo(peer, code, only);
            return;
        }
        catch (Exception ex)
        {
            // SendAsync reports network and file problems itself; anything else must not take the app down.
            AppLog.Error("Send failed", ex);
            session.Message = "ارسال انجام نشد؛ جزئیات در گزارش برنامه ثبت شد.";
            session.State = TransferState.Failed;
        }
    }

    // ================================================================== settings page

    FrameworkElement BuildSettings()
    {
        var s = new StackPanel { MaxWidth = 640, HorizontalAlignment = HorizontalAlignment.Left };
        s.Children.Add(ToolUi.Label("تنظیمات انتقال", 24, ToolUi.Text, FontWeights.Bold));
        s.Children.Add(Spacer(10));

        var name = ToolUi.Input(TransferSettings.Current.Alias, 280);
        var saveName = ToolUi.Button("ذخیره", true, (_, _) =>
        {
            var v = name.Text.Trim();
            TransferSettings.Update(t => t.Alias = v.Length == 0 ? TransferSettings.DefaultAlias() : v[..Math.Min(40, v.Length)]);
            name.Text = TransferSettings.Current.Alias;
            RefreshIdentity();
            _node?.Refresh();
            Toast("نام دستگاه ذخیره شد");
        });
        var nameRow = new StackPanel { Orientation = Orientation.Horizontal };
        nameRow.Children.Add(name); nameRow.Children.Add(saveName);
        var nameCard = new StackPanel();
        nameCard.Children.Add(CardTitle("\uE7EF", "نام این رایانه"));
        nameCard.Children.Add(ToolUi.Label("گوشی‌ها این نام را در فهرست دستگاه‌های نزدیک می‌بینند.", 12.5, ToolUi.Muted));
        nameRow.Margin = new Thickness(0, 10, 0, 0);
        nameCard.Children.Add(nameRow);
        s.Children.Add(Card(nameCard)); s.Children.Add(Spacer(12));

        RenderShortcut();
        s.Children.Add(Card(_shortcut)); s.Children.Add(Spacer(12));

        var options = new StackPanel();
        options.Children.Add(CardTitle("\uE713", "رفتار"));
        var always = ToolUi.Check("همیشه برای گوشی‌ها قابل مشاهده باشد (حتی وقتی این پنجره بسته است)", TransferSettings.Current.AlwaysOn);
        always.Click += (_, _) => { TransferSettings.Update(t => t.AlwaysOn = always.IsChecked == true); TransferHub.ApplyBackgroundSetting(); };
        var open = ToolUi.Check("پس از دریافت، پوشه باز شود", TransferSettings.Current.OpenFolderWhenDone);
        open.Click += (_, _) => TransferSettings.Update(t => t.OpenFolderWhenDone = open.IsChecked == true);
        var copyDone = ToolUi.Check("پس از دریافت، فایل‌ها آمادهٔ چسباندن شوند (Ctrl+V)", TransferSettings.Current.CopyWhenDone);
        copyDone.Click += (_, _) => TransferSettings.Update(t => t.CopyWhenDone = copyDone.IsChecked == true);
        var sort = ToolUi.Check("عکس، فیلم، صدا و سند هر کدام در پوشهٔ خودش ذخیره شود (Images، Videos، …)", TransferSettings.Current.SortByKind);
        sort.Click += (_, _) => TransferSettings.Update(t => t.SortByKind = sort.IsChecked == true);
        options.Children.Add(always); options.Children.Add(sort); options.Children.Add(open); options.Children.Add(copyDone);

        // Optional receive PIN: other LocalSend/Negarkhaneh apps must enter it before a request reaches you.
        options.Children.Add(ToolUi.Label("رمز دریافت (PIN، اختیاری): اگر تعیین شود، دستگاه‌های دیگر پیش از ارسال باید آن را وارد کنند. صفحهٔ وب کد QR کلید جداگانهٔ خودش را دارد.", 12.5, ToolUi.Muted));
        var pin = new PasswordBox { Width = 160, Password = TransferSettings.Current.ReceivePin, Padding = new Thickness(8, 6, 8, 6), FlowDirection = FlowDirection.LeftToRight, MaxLength = 32, Background = ToolUi.SurfaceHi, Foreground = ToolUi.Text, CaretBrush = ToolUi.Text, BorderBrush = ToolUi.Border };
        var pinRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        pinRow.Children.Add(pin);
        pinRow.Children.Add(ToolUi.Button("ذخیرهٔ رمز", false, (_, _) =>
        {
            var v = pin.Password.Trim();
            if (v.Length is > 0 and < 4) { Toast("رمز باید دست‌کم ۴ نویسه باشد"); return; }
            TransferSettings.Update(t => t.ReceivePin = v);
            Toast(v.Length == 0 ? "رمز دریافت برداشته شد" : "رمز دریافت ذخیره شد");
        }));
        options.Children.Add(pinRow);
        var folderRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        folderRow.Children.Add(Ghost("تغییر پوشهٔ دریافت", (_, _) => ChangeFolder()));
        options.Children.Add(folderRow);
        s.Children.Add(Card(options)); s.Children.Add(Spacer(12));

        var trust = new StackPanel();
        trust.Children.Add(CardTitle("\uE72E", "دستگاه‌های مورد اعتماد"));
        trust.Children.Add(ToolUi.Label("فایل‌های این دستگاه‌ها بدون پرسش و بدون رمز در پوشهٔ دریافت ذخیره می‌شود. برای افزودن، یک بار از گوشی فایل بفرستید و هنگام پذیرفتن، «همیشه بپذیر» را تیک بزنید. دستگاه از روی گواهی امنیتی‌اش شناخته می‌شود، نه از روی نام. اگر می‌خواهید وقتی این پنجره بسته است هم دریافت شود، «همیشه قابل مشاهده» را روشن کنید.", 12.5, ToolUi.Muted));
        _trusted.Margin = new Thickness(0, 8, 0, 0);
        trust.Children.Add(_trusted);
        RenderTrusted();
        s.Children.Add(Card(trust)); s.Children.Add(Spacer(12));

        var net = new StackPanel();
        net.Children.Add(CardTitle("\uE701", "شبکه و فایروال"));
        var info = ToolUi.Label("", 12.5, ToolUi.Muted);
        net.Children.Add(info);
        var fw = ToolUi.Button("اجازه در فایروال ویندوز", false, async (_, _) => await AllowFirewall());
        fw.HorizontalAlignment = HorizontalAlignment.Left;
        fw.Margin = new Thickness(0, 10, 0, 0);
        net.Children.Add(fw);
        s.Children.Add(Card(net));
        s.IsVisibleChanged += (_, _) =>
        {
            if (!s.IsVisible) return;
            RenderTrusted();
            var ips = string.Join("، ", PhoneSession.Addresses().Take(3).Select(a => a.ToString()));
            info.Text = _node == null ? "سرویس انتقال فعال نیست." :
                $"نشانی این رایانه: {(ips.Length > 0 ? ips : "—")}\nکد این رایانه برای اتصال گوشی: {FileKinds.Ltr(TransferProtocol.ShortCode(_node.Fingerprint))}\nپورت LocalSend (HTTPS): {_node.Port}\nپورت صفحهٔ مرورگر: {_node.WebPort}\n" +
                $"کشف خودکار: {(_node.MulticastListening ? "فعال" : "در دسترس نیست؛ از «جستجوی کامل» استفاده کنید")}";
        };
        return new ScrollViewer { Content = s, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden };
    }

    void RenderShortcut()
    {
        _shortcut.Children.Clear();
        _shortcut.Children.Add(CardTitle("\uE765", "میانبر دریافت"));
        _shortcut.Children.Add(ToolUi.Label("از هر برنامه‌ای این کلیدها را بزنید تا صفحهٔ دریافت جلو بیاید؛ فشار دوباره آن را کنار می‌گذارد. برای عوض کردن، روی کادر کلیک کنید و ترکیب تازه را فشار دهید.", 12.5, ToolUi.Muted));
        var state = ToolUi.Label("", 12, ToolUi.Muted);
        void ShowState(HotkeyResult r)
        {
            (state.Text, state.Foreground) = r switch
            {
                HotkeyResult.Ok => ("✓ فعال است", ToolUi.Success),
                HotkeyResult.Disabled => ("میانبر خاموش است", ToolUi.Muted),
                HotkeyResult.ConflictInternal => ("⚠ " + TransferShortcut.Status?.Detail + "؛ ترکیب دیگری بگذارید", ToolUi.Gold),
                _ => ("⚠ برنامهٔ دیگری این ترکیب را گرفته است؛ ترکیب دیگری بگذارید", ToolUi.Gold)
            };
        }
        var t = TransferSettings.Current;
        var editor = (FrameworkElement)Desktop.DesktopStudioView.ShortcutEditor(t.HotkeyModifiers, t.HotkeyKey, TransferShortcut.Id, (m, k) => ShowState(TransferShortcut.Set(m, k)));
        editor.IsKeyboardFocusWithinChanged += (_, _) => TransferShortcut.Choosing = editor.IsKeyboardFocusWithin;
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        row.Children.Add(editor);
        row.Children.Add(Ghost("پیش‌فرض", (_, _) => { TransferShortcut.Set(TransferShortcut.DefaultModifiers, TransferShortcut.DefaultKey); RenderShortcut(); }).Also(b => { b.Margin = new Thickness(8, 0, 0, 0); b.VerticalAlignment = VerticalAlignment.Top; }));
        row.Children.Add(Ghost("بدون میانبر", (_, _) => { TransferShortcut.Set(0, 0); RenderShortcut(); }).Also(b => { b.Margin = new Thickness(6, 0, 0, 0); b.VerticalAlignment = VerticalAlignment.Top; }));
        _shortcut.Children.Add(row);
        state.Margin = new Thickness(0, 4, 0, 0);
        _shortcut.Children.Add(state);
        if (TransferShortcut.Status is { } status) ShowState(status.Result);
    }

    void RenderTrusted()
    {
        _trusted.Children.Clear();
        var devices = TransferSettings.Current.Trusted;
        if (devices.Count == 0) _trusted.Children.Add(ToolUi.Label("هنوز دستگاهی اضافه نشده است.", 12.5, ToolUi.Text));
        foreach (var d in devices)
        {
            var row = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
            var remove = Ghost("حذف", (_, _) => { TransferSettings.Forget(d.Fingerprint); RenderTrusted(); Toast($"«{d.Name}» دیگر مورد اعتماد نیست"); });
            System.Windows.Automation.AutomationProperties.SetName(remove, "حذف " + d.Name);
            DockPanel.SetDock(remove, Dock.Right);
            row.Children.Add(remove);
            row.Children.Add(Glyph("\uE8EA", 16, ToolUi.AccentHi, new Thickness(0, 0, 10, 0)));
            var text = ToolUi.Label($"{d.Name}  ·  کد {FileKinds.Ltr(TransferProtocol.ShortCode(d.Fingerprint))}", 13, ToolUi.Text);
            text.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(text);
            _trusted.Children.Add(row);
        }
    }

    void ChangeFolder()
    {
        if (ShellActions.PickFolder(TransferSettings.Current.SaveFolder, this) is { } folder)
        {
            TransferSettings.Update(t => t.SaveFolder = folder);
            _folderText.Text = folder;
        }
    }

    void BuildFirewallBanner()
    {
        var g = new DockPanel();
        var button = ToolUi.Button("اجازه بده", true, async (_, _) => await AllowFirewall());
        button.Padding = new Thickness(14, 5, 14, 5);
        DockPanel.SetDock(button, Dock.Right);
        g.Children.Add(button);
        var close = Glyph("\uE711", 10, ToolUi.Muted, new Thickness(12, 0, 4, 0));
        close.Cursor = Cursors.Hand;
        close.MouseLeftButtonUp += (_, _) => _firewallBanner.Visibility = Visibility.Collapsed;
        DockPanel.SetDock(close, Dock.Right);
        g.Children.Add(close);
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(Glyph("\uE7BA", 16, ToolUi.Gold, new Thickness(0, 0, 10, 0)));
        row.Children.Add(ToolUi.Label("اگر گوشی این رایانه را نمی‌بیند، فایروال ویندوز اتصال را بسته است. یک‌بار اجازه دهید (فقط شبکهٔ خانگی).", 12.5, ToolUi.Text));
        g.Children.Add(row);
        _firewallBanner.Child = g;
        _firewallBanner.Background = ToolUi.Frozen("#26E5B85B");
        _firewallBanner.BorderBrush = ToolUi.Frozen("#66E5B85B");
        _firewallBanner.BorderThickness = new Thickness(1);
        _firewallBanner.CornerRadius = new CornerRadius(14);
        _firewallBanner.Padding = new Thickness(14, 9, 10, 9);
        _firewallBanner.Margin = new Thickness(0, 0, 0, 14);
    }

    async Task AllowFirewall()
    {
        bool ok = await TransferFirewall.AllowAsync();
        if (ok) _firewallBanner.Visibility = Visibility.Collapsed;
        Toast(ok ? "دسترسی فایروال باز شد" : "اجازهٔ فایروال داده نشد");
    }

    // ================================================================== overlays

    void ShowOverlay(UIElement content, double width = 470)
    {
        _overlayCard.Width = width;
        _overlayCard.Child = content;
        _overlayCard.Background = ToolUi.Frozen("#F2101C35");
        _overlayCard.BorderBrush = ToolUi.Border;
        _overlayCard.BorderThickness = new Thickness(1);
        _overlayCard.CornerRadius = new CornerRadius(24);
        _overlayCard.Padding = new Thickness(26, 24, 26, 22);
        _overlayCard.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 40, ShadowDepth = 8, Opacity = 0.5, Color = Colors.Black };
        _overlay.Visibility = Visibility.Visible;
        _overlay.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)));
        var scale = new ScaleTransform(0.94, 0.94);
        _overlayCard.RenderTransformOrigin = new Point(0.5, 0.5);
        _overlayCard.RenderTransform = scale;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
    }

    void HideOverlay()
    {
        _onTick = null;
        _tick.Stop();
        _overlay.Visibility = Visibility.Collapsed;
        _overlayCard.Child = null;
        if (_closed) return;
        // Another card may have covered a question, a message or a transfer: bring that back, so no result goes unseen.
        if (_askCard is { } card && _pendingAsk is { Task.IsCompleted: false }) ShowOverlay(card);
        else if (_texts.Count > 0) ShowOverlay(_texts[0]);
        else if (_incoming is { } incoming && !_seen.Contains(incoming)) ShowProgress(incoming, null);
        else if (_outgoing is { } running && !_seen.Contains(running.Session)) ShowProgress(running.Session, running.Peer);
    }

    /// <summary>Incoming request card. Resolves to the save folder, or null when declined / closed.</summary>
    Task<string?> AskAsync(IncomingRequest r, CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pendingAsk?.TrySetResult(null);
        _pendingAsk = tcs;
        BringToFront();
        Go(0);
        var s = new StackPanel();
        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition());
        head.Children.Add(new Border
        {
            Width = 56, Height = 56, CornerRadius = new CornerRadius(28),
            Background = new LinearGradientBrush(Color.FromRgb(20, 184, 166), Color.FromRgb(14, 116, 144), 45),
            Child = Glyph(r.ViaBrowser ? "\uE774" : r.Type == "mobile" ? "\uE8EA" : "\uE977", 24, Brushes.White)
        });
        var t = new StackPanel { Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        t.Children.Add(ToolUi.Label($"«{r.Alias}» می‌خواهد فایل بفرستد", 17, ToolUi.Text, FontWeights.Bold));
        t.Children.Add(ToolUi.Label($"{TransferProtocol.Fa(r.Files.Count)} فایل  ·  {TransferProtocol.Size(r.Total)}  ·  {FileKinds.Ltr(r.Address.ToString())}" + (r.ViaBrowser ? "  ·  از مرورگر" : ""), 12.5, ToolUi.Muted));
        Grid.SetColumn(t, 1);
        head.Children.Add(t);
        s.Children.Add(head);

        var list = new StackPanel { Margin = new Thickness(0, 16, 0, 0) };
        foreach (var f in r.Files.Take(6)) list.Children.Add(FileRow(f.FileName, f.Size, null));
        if (r.Files.Count > 6) list.Children.Add(ToolUi.Label($"و {TransferProtocol.Fa(r.Files.Count - 6)} فایل دیگر", 12, ToolUi.Muted));
        s.Children.Add(new Border { Background = ToolUi.Frozen("#660B1426"), CornerRadius = new CornerRadius(14), Padding = new Thickness(12, 8, 12, 8), Child = list });
        s.Children.Add(ToolUi.Label("ذخیره در: " + TransferSettings.Current.SaveFolder, 11.5, ToolUi.Muted));
        ((FrameworkElement)s.Children[^1]).Margin = new Thickness(2, 8, 0, 0);

        CheckBox? always = null;
        if (r.Verified is { } proven)
        {
            always = ToolUi.Check("همیشه بپذیر: از این به بعد فایل‌های این دستگاه بدون پرسش دریافت شود", false);
            always.Margin = new Thickness(0, 12, 0, 0);
            always.ToolTip = "فقط برای گوشی خودتان. از «تنظیمات» همین پنجره می‌توانید حذفش کنید.";
            s.Children.Add(always);
            s.Children.Add(ToolUi.Label($"کد این دستگاه: {FileKinds.Ltr(TransferProtocol.ShortCode(proven))}", 11.5, ToolUi.Muted));
        }

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 18, 0, 0) };
        var accept = ToolUi.Button("پذیرفتن", true, (_, _) =>
        {
            if (always?.IsChecked == true) { TransferSettings.Trust(r.Verified!, r.Alias); RenderTrusted(); }
            tcs.TrySetResult(TransferSettings.Current.SaveFolder); HideOverlay(); });
        var decline = ToolUi.Button("رد کردن", false, (_, _) => { tcs.TrySetResult(null); HideOverlay(); });
        accept.MinWidth = 130;
        buttons.Children.Add(accept); buttons.Children.Add(decline);
        s.Children.Add(buttons);
        _onTick = null;
        _askCard = s;
        ShowOverlay(s);
        // The window has just jumped in front of whatever the user was typing in: a space or Enter meant for that
        // must not accept a stranger's files. Tab leads to the buttons.
        s.Focusable = true;
        s.FocusVisualStyle = null;
        s.Focus();
        var reg = ct.Register(() => Dispatcher.BeginInvoke(() =>
        {
            if (!tcs.TrySetResult(null) || _closed) return;
            if (ReferenceEquals(_overlayCard.Child, s)) HideOverlay();
            Toast($"«{r.Alias}» درخواست را پس گرفت");
        }));
        tcs.Task.ContinueWith(_ => reg.Dispose(), TaskScheduler.Default);
        return tcs.Task;
    }

    void ShowText(IncomingRequest r)
    {
        BringToFront();
        var text = r.Text ?? "";
        var s = new StackPanel();
        void Close() { _texts.Remove(s); HideOverlay(); }
        s.Children.Add(CardTitle("\uE8BD", $"پیام از «{r.Alias}»"));
        var box = ToolUi.Input(text);
        box.IsReadOnly = true; box.TextWrapping = TextWrapping.Wrap; box.MaxHeight = 260; box.MinHeight = 80;
        box.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        box.Margin = new Thickness(0, 6, 0, 0);
        s.Children.Add(box);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 16, 0, 0) };
        buttons.Children.Add(ToolUi.Button("کپی", true, (_, _) => { ShellActions.TrySetClipboardText(text); Close(); Toast("متن کپی شد"); }));
        if (Uri.TryCreate(text.Trim(), UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
            buttons.Children.Add(ToolUi.Button("باز کردن لینک", false, (_, _) => { ShellActions.OpenPath(uri.AbsoluteUri); Close(); }));
        buttons.Children.Add(ToolUi.Button("بستن", false, (_, _) => Close()));
        s.Children.Add(buttons);
        if (_texts.Count >= 20) return;
        _texts.Add(s);
        if (_texts.Count > 1 || _pendingAsk is { Task.IsCompleted: false }) return; // its turn comes when the card on the screen is closed
        _onTick = null;
        ShowOverlay(s);
    }

    /// <summary>Live progress card for both directions.</summary>
    void ShowProgress(TransferSession session, Peer? peer)
    {
        var s = new StackPanel();
        s.Children.Add(CardTitle(session.Incoming ? "\uE896" : "\uE724", session.Incoming ? $"دریافت از «{session.PeerAlias}»" : $"ارسال به «{session.PeerAlias}»"));
        var percent = ToolUi.Label("۰٪", 38, ToolUi.Text, FontWeights.Bold);
        percent.Margin = new Thickness(0, 6, 0, 0);
        s.Children.Add(percent);
        var (track, fill) = Bar(10);
        s.Children.Add(track);
        var detail = ToolUi.Label("", 12.5, ToolUi.Muted);
        detail.Margin = new Thickness(0, 8, 0, 0);
        s.Children.Add(detail);
        var copied = ToolUi.Label("", 12, ToolUi.AccentHi);

        var rows = new StackPanel();
        var bars = new List<(TransferItem Item, Border Fill, Grid Track, TextBlock State)>();
        foreach (var item in session.Items.Take(60))
        {
            var (t, f) = Bar(4);
            var state = ToolUi.Label("", 11, ToolUi.Muted);
            rows.Children.Add(FileRow(item.Name, item.Size, (t, state)));
            bars.Add((item, f, t, state));
        }
        s.Children.Add(new Border
        {
            Background = ToolUi.Frozen("#660B1426"), CornerRadius = new CornerRadius(14), Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(0, 14, 0, 0),
            Child = new ScrollViewer { Content = rows, MaxHeight = 210, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }
        });

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 18, 0, 0) };
        var cancel = ToolUi.Button("لغو", false, (_, _) =>
        {
            if (session.Incoming) _node?.Receiver.CancelActive();
            else session.Cancel.Cancel();
        });
        var close = ToolUi.Button("بستن", true, (_, _) => HideOverlay()) ;
        var reveal = ToolUi.Button("نمایش در پوشه", false, (_, _) =>
        {
            if (session.Items.FirstOrDefault(i => i.State == TransferState.Done)?.Path is { } p) ShellActions.RevealInExplorer(p);
        });
        var retry = ToolUi.Button("تلاش دوباره", false, async (_, _) =>
        {
            if (peer == null || _outgoing is not { } last || last.Session != session) return;
            // Only what did not arrive goes again, whatever is selected by now.
            var rest = last.Entries.Where((_, i) => session.Items[i].State != TransferState.Done).ToList();
            await SendTo(peer, only: rest.Count > 0 ? rest : last.Entries);
        });
        string[] Arrived() => session.Items.Where(i => i.State == TransferState.Done && i.Path != null).Select(i => i.Path!).ToArray();
        var openOne = ToolUi.Button("باز کردن", false, (_, _) => { if (Arrived() is [var only]) OpenReceived(only); });
        var copyAll = ToolUi.Button("کپی", false, (_, _) => copied!.Text = ShellActions.TrySetClipboardFiles(Arrived()) ? "کپی شد؛ با Ctrl+V بچسبانید" : "کپی نشد؛ دوباره بزنید");
        copyAll.ToolTip = "فایل‌ها آمادهٔ چسباندن در پوشه، پیام‌رسان یا ایمیل می‌شوند";
        openOne.MinWidth = copyAll.MinWidth = 74;
        close.Visibility = reveal.Visibility = retry.Visibility = openOne.Visibility = copyAll.Visibility = Visibility.Collapsed;
        buttons.Children.Add(close); buttons.Children.Add(openOne); buttons.Children.Add(reveal); buttons.Children.Add(copyAll); buttons.Children.Add(retry); buttons.Children.Add(cancel);
        s.Children.Add(buttons);
        copied.Margin = new Thickness(0, 8, 0, 0);
        s.Children.Add(copied);
        ShowOverlay(s, 520);

        bool finishedShown = false;
        _onTick = () =>
        {
            double frac = session.Fraction;
            percent.Text = TransferProtocol.Fa((long)Math.Round(frac * 100)) + "٪";
            fill.Width = track.ActualWidth * frac;
            double speed = session.SampleSpeed();
            if (!session.Finished)
            {
                detail.Text = session.Message ?? $"{TransferProtocol.Size(session.Done)} از {TransferProtocol.Size(session.Total)}" +
                    (speed > 0 ? $"  ·  {TransferProtocol.Speed(speed)}" : "") +
                    (session.Remaining(speed) is { } left ? $"  ·  {TransferProtocol.Eta(left)} مانده" : "");
            }
            foreach (var (item, f, t, st) in bars)
            {
                f.Width = item.Size == 0 ? (item.State == TransferState.Done ? t.ActualWidth : 0) : t.ActualWidth * Math.Clamp((double)item.Done / item.Size, 0, 1);
                f.Background = item.State switch { TransferState.Done => ToolUi.Success, TransferState.Failed => ToolUi.Danger, _ => ToolUi.AccentHi };
                st.Text = item.State switch { TransferState.Done => "✓", TransferState.Failed => "ناموفق", TransferState.Running => "", _ => "" };
            }
            if (session.Finished && !finishedShown)
            {
                finishedShown = true;
                _seen.Add(session);
                bool good = session.State == TransferState.Done;
                detail.Text = session.Message ?? "";
                detail.Foreground = good ? ToolUi.Success : ToolUi.Danger;
                fill.Background = good ? ToolUi.Success : ToolUi.Danger;
                cancel.Visibility = Visibility.Collapsed;
                close.Visibility = Visibility.Visible;
                int arrived = session.Incoming ? Arrived().Length : 0;
                reveal.Visibility = copyAll.Visibility = arrived > 0 ? Visibility.Visible : Visibility.Collapsed;
                openOne.Visibility = arrived == 1 ? Visibility.Visible : Visibility.Collapsed;
                retry.Visibility = !good && !session.Incoming && peer != null ? Visibility.Visible : Visibility.Collapsed;
            }
        };
        _tick.Start();
    }

    FrameworkElement FileRow(string name, long size, (Grid Track, TextBlock State)? progress)
    {
        var g = new Grid { Margin = new Thickness(0, 5, 0, 5) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.Children.Add(Glyph(KindGlyph(name), 15, ToolUi.AccentHi, new Thickness(0, 0, 10, 0)));
        var middle = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        middle.Children.Add(new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 12.5, Foreground = ToolUi.Text });
        if (progress is { } p) { p.Track.Margin = new Thickness(0, 4, 0, 0); middle.Children.Add(p.Track); }
        Grid.SetColumn(middle, 1);
        g.Children.Add(middle);
        var right = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        if (progress is { } q) { q.State.Margin = new Thickness(0, 0, 8, 0); right.Children.Add(q.State); }
        right.Children.Add(ToolUi.Label(TransferProtocol.Size(size), 11.5, ToolUi.Muted));
        Grid.SetColumn(right, 2);
        g.Children.Add(right);
        return g;
    }

    internal const string AndroidAppUrl = "https://github.com/seyedebrahim0211-oss/Shamsa/releases/latest/download/Negarkhaneh-Android.apk";

    /// <summary>Download code for the Android companion, and the short code the user compares when the phone connects.</summary>
    async Task ShowAndroidAppAsync()
    {
        if (await MissingOnServerAsync(AndroidAppUrl))
        {
            if (!_closed) Toast("نسخهٔ اندروید هنوز منتشر نشده است؛ فعلاً LocalSend یا کد QR مرورگر را استفاده کنید");
            return;
        }
        if (_closed) return;
        var s = new StackPanel();
        s.Children.Add(CardTitle("\uE8EA", "اپ نگارخانه برای اندروید"));
        s.Children.Add(ToolUi.Label("والپیپر، کم‌حجم کردن، تبدیل فرمت و پاک‌سازی حافظه روی خود گوشی؛ وصل به همین برنامه. کد را با دوربین گوشی اسکن و فایل را نصب کنید (اندروید ۱۰ به بالا).", 12.5, ToolUi.Muted));
        var big = new Image { Width = 210, Height = 210, Source = Qr(AndroidAppUrl) };
        s.Children.Add(new Border { Background = Brushes.White, CornerRadius = new CornerRadius(18), Padding = new Thickness(10), Margin = new Thickness(0, 16, 0, 12), HorizontalAlignment = HorizontalAlignment.Center, Child = big });
        if (_node != null)
        {
            s.Children.Add(ToolUi.Label("هنگام «اتصال به رایانه» روی گوشی باید همین کد را ببینید:", 12.5, ToolUi.Muted));
            var code = ToolUi.Label(FileKinds.Ltr(TransferProtocol.ShortCode(_node.Fingerprint)), 22, ToolUi.Text, FontWeights.Bold);
            code.HorizontalAlignment = HorizontalAlignment.Center;
            s.Children.Add(code);
        }
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 14, 0, 0) };
        buttons.Children.Add(ToolUi.Button("کپی لینک", false, (_, _) => { ShellActions.TrySetClipboardText(AndroidAppUrl); Toast("لینک کپی شد"); }));
        buttons.Children.Add(ToolUi.Button("بستن", true, (_, _) => HideOverlay()));
        s.Children.Add(buttons);
        ShowOverlay(s, 430);
    }

    /// <summary>True only when the server says the file does not exist; without internet nothing is known.</summary>
    static async Task<bool> MissingOnServerAsync(string url)
    {
        try
        {
            using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(6) };
            using var request = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Head, url);
            using var response = await http.SendAsync(request);
            return response.StatusCode == HttpStatusCode.NotFound;
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or TaskCanceledException) { return false; }
    }

    void ShowQr(IPAddress? host = null)
    {
        if (_node?.WebLink(host) is not { } link) { Toast("به شبکهٔ خانگی وصل نیستید."); return; }
        var s = new StackPanel();
        s.Children.Add(CardTitle("\uE774", "ارسال با مرورگر گوشی"));
        s.Children.Add(ToolUi.Label(_selection.Count(e => e.Text == null) > 0
            ? $"کد را با دوربین گوشی اسکن کنید؛ {TransferProtocol.Fa(_selection.Count(e => e.Text == null))} فایل انتخاب‌شده در صفحه برای دانلود آماده است."
            : "کد را با دوربین گوشی اسکن کنید. هنوز فایلی انتخاب نکرده‌اید؛ گوشی فقط می‌تواند به رایانه بفرستد.", 12.5, ToolUi.Muted));
        var big = new Image { Width = 230, Height = 230, Source = Qr(link) };
        s.Children.Add(new Border { Background = Brushes.White, CornerRadius = new CornerRadius(18), Padding = new Thickness(10), Margin = new Thickness(0, 16, 0, 10), HorizontalAlignment = HorizontalAlignment.Center, Child = big });
        var l = ToolUi.Label(FileKinds.Ltr(link), 12, ToolUi.Muted);
        l.HorizontalAlignment = HorizontalAlignment.Center;
        s.Children.Add(l);
        // Cable and Wi-Fi, or a hotspot on top: only the user knows which one the phone is on.
        var others = PhoneSession.LanAddresses();
        if (others.Length > 1)
        {
            s.Children.Add(ToolUi.Label("اگر صفحه روی گوشی باز نشد، شبکهٔ دیگر را امتحان کنید:", 12, ToolUi.Muted));
            var networks = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 0) };
            foreach (var ip in others.Take(4)) networks.Children.Add(Ghost((link.Contains($"//{ip}:") ? "✓ " : "") + ip, (_, _) => ShowQr(ip)));
            s.Children.Add(networks);
        }
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 14, 0, 0) };
        buttons.Children.Add(ToolUi.Button("کپی لینک", false, (_, _) => { ShellActions.TrySetClipboardText(link); Toast("لینک کپی شد"); }));
        buttons.Children.Add(ToolUi.Button("بستن", true, (_, _) => HideOverlay()));
        s.Children.Add(buttons);
        ShowOverlay(s, 430);
    }

    void Toast(string text)
    {
        if (_overlay.Visibility == Visibility.Visible && _overlayCard.Child != null && _onTick != null) return;
        var root = (Grid)Content;
        var toast = new Border
        {
            Background = ToolUi.Frozen("#F21B2D52"), BorderBrush = ToolUi.Accent, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(99),
            Padding = new Thickness(18, 8, 18, 8), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 0, 24), Child = ToolUi.Label(text, 13, ToolUi.Text), IsHitTestVisible = false
        };
        root.Children.Add(toast);
        var fade = new DoubleAnimationUsingKeyFrames();
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(180))));
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(2200))));
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(2600))));
        fade.Completed += (_, _) => root.Children.Remove(toast);
        toast.BeginAnimation(OpacityProperty, fade);
    }

    void BringToFront()
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Show();
        Activate();
        Topmost = true; Topmost = false;
    }

    // ================================================================== small visual kit

    static TextBlock Glyph(string code, double size, Brush brush, Thickness? margin = null) => new()
    {
        Text = code, FontFamily = Icons, FontSize = size, Foreground = brush, Margin = margin ?? new Thickness(0),
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, FlowDirection = FlowDirection.LeftToRight
    };

    static string KindGlyph(string name) => TransferProtocol.MimeOf(name) switch
    {
        var m when m.StartsWith("image/") => "\uEB9F",
        var m when m.StartsWith("video/") => "\uE714",
        var m when m.StartsWith("audio/") => "\uE8D6",
        "text/plain" => "\uE8BD",
        _ => "\uE8A5"
    };

    static Border Card(UIElement child, Thickness? padding = null) => new()
    {
        Background = Glass, BorderBrush = Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(20),
        Padding = padding ?? new Thickness(18, 16, 18, 16), Child = child
    };

    static FrameworkElement CardTitle(string glyph, string text)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        row.Children.Add(Glyph(glyph, 16, ToolUi.AccentHi, new Thickness(0, 0, 9, 0)));
        row.Children.Add(ToolUi.Label(text, 15, ToolUi.Text, FontWeights.SemiBold));
        return row;
    }

    static FrameworkElement Step(string n, string text)
    {
        var g = new Grid { Margin = new Thickness(0, 4, 0, 4) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.Children.Add(new Border { Width = 22, Height = 22, CornerRadius = new CornerRadius(11), Background = ToolUi.SurfaceHi, Child = ToolUi.Label(n, 11.5, ToolUi.AccentHi, FontWeights.Bold).Also(l => { l.HorizontalAlignment = HorizontalAlignment.Center; l.VerticalAlignment = VerticalAlignment.Center; }) });
        var t = ToolUi.Label(text, 12.5, ToolUi.Text);
        t.Margin = new Thickness(10, 1, 0, 0);
        Grid.SetColumn(t, 1);
        g.Children.Add(t);
        return g;
    }

    static Button Ghost(string text, RoutedEventHandler click)
    {
        var b = ToolUi.Button(text, false, click);
        b.MinWidth = 0;
        b.Padding = new Thickness(14, 6, 14, 6);
        b.Background = ToolUi.Frozen("#991B2D52");
        b.BorderBrush = Line;
        return b;
    }

    static Border Tile(string glyph, string text, Action click)
    {
        var s = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        s.Children.Add(Glyph(glyph, 24, ToolUi.AccentHi));
        var l = ToolUi.Label(text, 12.5, ToolUi.Text);
        l.HorizontalAlignment = HorizontalAlignment.Center;
        l.Margin = new Thickness(0, 6, 0, 0);
        s.Children.Add(l);
        var tile = new Border
        {
            Width = 92, Height = 92, Margin = new Thickness(0, 0, 10, 0), CornerRadius = new CornerRadius(20),
            Background = Glass, BorderBrush = Line, BorderThickness = new Thickness(1), Cursor = Cursors.Hand, Child = s
        };
        tile.MouseEnter += (_, _) => { tile.Background = GlassHi; tile.BorderBrush = ToolUi.Accent; };
        tile.MouseLeave += (_, _) => { tile.Background = Glass; tile.BorderBrush = Line; };
        tile.MouseLeftButtonUp += (_, _) => click();
        return tile;
    }

    static (Grid Track, Border Fill) Bar(double height)
    {
        var track = new Grid { Height = height, ClipToBounds = true };
        track.Children.Add(new Border { Background = ToolUi.Frozen("#801B2D52"), CornerRadius = new CornerRadius(height / 2) });
        var fill = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Left, Width = 0, CornerRadius = new CornerRadius(height / 2),
            Background = new LinearGradientBrush(Color.FromRgb(45, 212, 191), Color.FromRgb(20, 184, 166), 0)
        };
        track.Children.Add(fill);
        return (track, fill);
    }

    static FrameworkElement Spacer(double h) => new Border { Height = h };

    static FrameworkElement Glow(Color color, double size, HorizontalAlignment h, VerticalAlignment v, Thickness margin) => new Ellipse
    {
        Width = size, Height = size, HorizontalAlignment = h, VerticalAlignment = v, Margin = margin, IsHitTestVisible = false,
        Fill = new RadialGradientBrush(color, Color.FromArgb(0, color.R, color.G, color.B))
    };

    /// <summary>Pulsing rings around a round badge, like LocalSend's "waiting" screen.</summary>
    static FrameworkElement Radar(double size, string glyph, double glyphSize)
    {
        var g = new Grid { Width = size, Height = size, HorizontalAlignment = HorizontalAlignment.Center };
        for (int i = 0; i < 3; i++)
        {
            var ring = new Ellipse { Stroke = ToolUi.AccentHi, StrokeThickness = 1.6, Opacity = 0, RenderTransformOrigin = new Point(0.5, 0.5) };
            var scale = new ScaleTransform(0.4, 0.4);
            ring.RenderTransform = scale;
            var begin = TimeSpan.FromSeconds(i * 0.95);
            var dur = new Duration(TimeSpan.FromSeconds(2.85));
            var grow = new DoubleAnimation(0.42, 1, dur) { BeginTime = begin, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase { EasingMode = EasingMode.EaseOut } };
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
            ring.BeginAnimation(OpacityProperty, new DoubleAnimation(0.75, 0, dur) { BeginTime = begin, RepeatBehavior = RepeatBehavior.Forever });
            g.Children.Add(ring);
        }
        g.Children.Add(new Ellipse { Width = size * 0.62, Height = size * 0.62, Fill = new RadialGradientBrush(Color.FromArgb(60, 20, 184, 166), Color.FromArgb(0, 20, 184, 166)) });
        var badge = new Border
        {
            Width = size * 0.44, Height = size * 0.44, CornerRadius = new CornerRadius(size * 0.22),
            Background = new LinearGradientBrush(Color.FromRgb(20, 184, 166), Color.FromRgb(14, 116, 144), 45),
            BorderBrush = ToolUi.Frozen("#662DD4BF"), BorderThickness = new Thickness(2),
            Child = Glyph(glyph, glyphSize, Brushes.White),
            Effect = new System.Windows.Media.Effects.DropShadowEffect { Color = Color.FromRgb(20, 184, 166), BlurRadius = 30, ShadowDepth = 0, Opacity = 0.6 }
        };
        g.Children.Add(badge);
        return g;
    }

    static void Appear(FrameworkElement e, double offset)
    {
        var move = new TranslateTransform(0, offset);
        e.RenderTransform = move;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        e.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(240)) { EasingFunction = ease });
        move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(offset, 0, TimeSpan.FromMilliseconds(280)) { EasingFunction = ease });
    }

    static BitmapImage Qr(string text)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(text, QRCodeGenerator.ECCLevel.M);
        using var code = new PngByteQRCode(data);
        using var stream = new MemoryStream(code.GetGraphic(10, [11, 20, 38, 255], [255, 255, 255, 255], false));
        var bitmap = new BitmapImage();
        bitmap.BeginInit(); bitmap.CacheOption = BitmapCacheOption.OnLoad; bitmap.StreamSource = stream; bitmap.EndInit();
        bitmap.Freeze();
        return bitmap;
    }

    static string Shorten(string s, int n) { s = s.ReplaceLineEndings(" "); return s.Length <= n ? s : s[..n] + "…"; }
}

internal static class FluentExtensions
{
    public static T Also<T>(this T value, Action<T> act) { act(value); return value; }
}
