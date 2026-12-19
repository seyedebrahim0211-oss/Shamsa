using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Shamsa.Desktop;
using Shamsa.Desktop.Launcher;
using Shamsa.Desktop.Voice;
using Shamsa.Desktop.Shell;
using Shamsa.Desktop.TopBar;
using Shamsa.Desktop.Widgets;
using Shamsa.Desktop.ControlCenter;
using Shamsa.Recording;

namespace Shamsa.Views;

internal static partial class QuickPanel
{
    static Window? window;
    internal static Action? Shelf;
    static readonly StackPanel body = new();
    static readonly TextBlock message = Label("");
    static readonly Brush Aqua = new SolidColorBrush(Color.FromRgb(104,231,211));
    static readonly Brush Night = new SolidColorBrush(Color.FromRgb(12,24,44));
    static readonly Brush Slate = new SolidColorBrush(Color.FromRgb(30,53,79));

    static TextBlock Label(string s,double size=14) => new() { Text=s, TextWrapping=TextWrapping.Wrap,FontSize=size,
        Foreground=Brushes.White,Margin=new Thickness(5,6,5,6) };
    static TextBox Box(string hint,bool multiline=false) => new() { ToolTip=hint,AcceptsReturn=multiline,
        TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,MinHeight=multiline?105:34,
        MaxHeight=multiline?180:60,Margin=new Thickness(4),Padding=new Thickness(8,4,8,4) };
    static StackPanel Stack(params UIElement[] children)
    {
        var p=new StackPanel();
        foreach(var c in children)p.Children.Add(c);
        return p;
    }
    static WrapPanel Row(params UIElement[] children)
    {
        var p=new WrapPanel();
        foreach(var c in children)p.Children.Add(c);
        return p;
    }
    static Border Card(params UIElement[] children) => new() { Child=Stack(children),Background=Slate,
        BorderBrush=new SolidColorBrush(Color.FromArgb(72,159,230,248)),BorderThickness=new Thickness(1),
        CornerRadius=new CornerRadius(18),Padding=new Thickness(12),Margin=new Thickness(4,5,4,7) };
    static Button Btn(string name,Action action)=>AsyncBtn(name,()=>{action();return Task.CompletedTask;});
    static Button AsyncBtn(string name,Func<Task> action)
    {
        var b=new Button { Content=name,Padding=new Thickness(12,6,12,6),Margin=new Thickness(3),MinHeight=34,
            Background=Night,Foreground=Brushes.White,BorderBrush=Aqua,Cursor=System.Windows.Input.Cursors.Hand };
        b.Click+=async (_,_)=>{
            b.IsEnabled=false;
            try { await action(); }
            catch(Exception ex){ message.Text=ex.Message; }
            finally { b.IsEnabled=true; }
        };
        return b;
    }
    static void Live(FrameworkElement owner,Action refresh,double seconds=1)
    {
        var timer=new DispatcherTimer { Interval=TimeSpan.FromSeconds(seconds) };
        void Tick(){try{refresh();}catch(Exception){timer.Stop();}}
        timer.Tick+=(_,_)=>Tick();
        owner.Loaded+=(_,_)=>{timer.Start();Tick();};
        owner.Unloaded+=(_,_)=>timer.Stop();
    }
    static void Page(Func<UIElement> build)
    {
        Open();
        message.Text="";
        body.Children.Clear();
        body.Children.Add(build());
        if(body.Parent is ScrollViewer scroll)scroll.ScrollToHome();
    }
    public static void Open()
    {
        pill?.Close();
        if(window!=null){
            if(!window.IsVisible)window.Show();
            window.WindowState=WindowState.Normal; window.Activate();return;
        }
        var work=SystemParameters.WorkArea;
        var panel=new Window { Title="نگارخانه · پنل سریع",Width=Math.Min(740,work.Width),Height=Math.Min(645,work.Height),
            Background=Night,Foreground=Brushes.White,FlowDirection=FlowDirection.RightToLeft,WindowStartupLocation=WindowStartupLocation.CenterScreen };
        window=panel;
        var scroll=new ScrollViewer {Content=body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        var dock=new DockPanel {Margin=new Thickness(14)};
        var header=Row(Btn("خانه",()=>Page(Home)),Btn("برنامه‌ریز",()=>Page(Agenda)),Btn("موسیقی",()=>Page(Music)),
            Btn("دستیار",()=>Page(Assistant)),Btn("ابزارها",()=>Page(Tools)),Btn("پنجره‌ها",()=>Page(Stage)),
            Btn("ناچ",Compact),Btn("نمای عریض",()=>{panel.Width=Math.Min(panel.Width>800?740:1060,work.Width);panel.Left=work.Left+(work.Width-panel.Width)/2;}));
        DockPanel.SetDock(header,Dock.Top);dock.Children.Add(header);
        message.Foreground=Aqua;
        DockPanel.SetDock(message,Dock.Bottom);dock.Children.Add(message);
        dock.Children.Add(scroll);panel.Content=dock;
        panel.Closed+=(_,_)=>{RestoreStage();body.Children.Clear();scroll.Content=null;dock.Children.Clear();window=null;};
        panel.Show();Page(Home);
    }

    static UIElement Home()
    {
        var stats=Label("",16);
        var state=new TopBarState();
        void Refresh()=>stats.Text=$"{DateTime.Now:HH:mm}   ·   CPU {state.CpuPercent:0}%   ·   RAM {state.RamPercent:0}%   ·   {state.NetName}";
        stats.Loaded+=(_,_)=>{state.Changed+=Refresh;state.Start(false);Refresh();};
        stats.Unloaded+=(_,_)=>{state.Changed-=Refresh;state.Dispose();};
        var command=Box("مثلاً تایمر پنج دقیقه");
        var run=Btn("اجرای فرمان",()=>{
            var s=DesktopSettingsStore.Current;
            var apps=LauncherModule.SharedIndex?.Apps ?? Array.Empty<LauncherResult>();
            var commands=VoiceCommands.Build(VoiceLanguage.Persian,s.Voice.WakeWord,apps,s.Layouts.Select(x=>x.Name));
            var m=VoiceIntents.Match(command.Text,s.Voice.WakeWord,commands,apps);
            if(m==null || m.Score<VoiceIntents.Threshold){message.Text="فرمان مشخص نیست";return;}
            if(m.Kind is VoiceIntentKind.CloseWindow or VoiceIntentKind.MinimizeWindow or VoiceIntentKind.Repeat)
            {message.Text="برای کنترل پنجرهٔ فعال از میانبر صوتی یا صفحهٔ پنجره‌ها استفاده کنید.";return;}
            if(MessageBox.Show(m.Description,"اجرای فرمان؟",MessageBoxButton.YesNo)==MessageBoxResult.Yes)
                message.Text=VoiceActions.Execute(m);
        });
        var voice=VoiceModule.HoldButton(()=>DesktopSettingsStore.Current,s=>message.Text=s);
        var day=Label("");
        Live(day,()=>day.Text=VoiceIntents.PersianDate(DateTime.Now)+PrayerLine(
            Shamsa.Desktop.Smart.Modes.PrayerClock.Next(DesktopSettingsStore.Current.Widgets)),30);
        var start=Row(Btn("شروع و جستجو",()=>Launch(false)),Btn("قفسه",()=>Shelf?.Invoke()),Btn("کلیپ‌بورد",()=>Launch(true)),
            Btn("کنترل‌سنتر",()=>{if(DesktopFeature.Find("controlcenter")?.IsRunning==true)DesktopEvents.RequestControlCenter();else DesktopFeature.ShowStudio("controlcenter");}),
            Btn("ویجت‌ها",()=>DesktopFeature.ShowStudio("widgets")),Btn("استندبای",Standby));
        var weather=new WidgetPlacement {Kind="weather"};
        var tiles=new WrapPanel();
        foreach(var tile in new[]{Card(WidgetViews.Build(weather,DesktopSettingsStore.Current)),
            Card(Label("امروز",17),Mini("tasks"),Mini("water")),Card(Mini("music"))})
        {tile.Width=302; tiles.Children.Add(tile);}
        return Stack(Card(stats,day,start),
            Card(Label("فرمان فارسی  ·  مثلاً «صدا روی پنجاه»"),command,Row(run,voice,Btn("ارسال به گوشی",PhoneWindow.Pick),Btn("دریافت از گوشی",()=>new PhoneWindow([]).Show()))),tiles);
    }
    internal static string PrayerLine(Shamsa.Desktop.Smart.Modes.PrayerClock.NextAzan? next) =>
        next == null ? "" : "   ·   "+Shamsa.Desktop.Smart.Modes.PrayerClock.Duration(next.Remaining)+
            " تا اذان "+Shamsa.Desktop.Notifications.PrayerBar.Short(next.Name);

    static Window? pill;
    static void Compact()
    {
        if(pill is { IsVisible:true }) {pill.Activate();return;}
        var work=SystemParameters.WorkArea;
        var line=Label("",13);
        line.TextWrapping=TextWrapping.NoWrap;line.TextTrimming=TextTrimming.CharacterEllipsis;
        line.MaxWidth=240;line.VerticalAlignment=VerticalAlignment.Center;
        var compact=new Window { Title="ناچ نگارخانه",WindowStyle=WindowStyle.None,ResizeMode=ResizeMode.NoResize,
            AllowsTransparency=true,Background=Brushes.Transparent,ShowInTaskbar=false,Topmost=true,
            Width=358,Height=54,Left=work.Left+(work.Width-358)/2,Top=work.Top+3,FlowDirection=FlowDirection.RightToLeft };
        pill=compact;
        Live(line,()=>{
            var remaining=focus-DateTime.UtcNow;
            var count=Data.Tasks.Count(t=>!t.Done && (t.At==null || t.At.Value.Date<=DateTime.Today));
            line.Text=DateTime.Now.ToString("HH:mm")+"   ·   "+(remaining.HasValue?
                (resting?"استراحت ":"تمرکز ")+remaining.Value.ToString(@"mm\:ss"):
                count+" کار   ·   "+Glasses+" لیوان");
        });
        var open=Btn("باز",Open);
        var close=Btn("×",compact.Close);
        var row=new DockPanel {LastChildFill=true};
        DockPanel.SetDock(close,Dock.Left);row.Children.Add(close);
        DockPanel.SetDock(open,Dock.Right);row.Children.Add(open);row.Children.Add(line);
        line.ToolTip="برای جابه‌جایی بکشید. برای باز کردن دوبار کلیک کنید.";
        line.MouseLeftButtonDown+=(_,eventArgs)=>{if(eventArgs.ClickCount==2)Open();else if(System.Windows.Input.Mouse.LeftButton==System.Windows.Input.MouseButtonState.Pressed)compact.DragMove();};
        compact.Content=new Border {CornerRadius=new CornerRadius(25),BorderBrush=Aqua,BorderThickness=new Thickness(1),
            Background=Night,Padding=new Thickness(10,4,10,4),Child=row};
        compact.Closed+=(_,_)=>pill=null;
        compact.Show();
        window?.Close();
    }

    static void Launch(bool clipboard)
    {
        if(LauncherModule.Instance is { IsRunning:true } launch)launch.Show(clipboard);
        else DesktopFeature.ShowStudio(clipboard?"clipboard":"launcher");
    }

    static readonly List<AppWindow> hidden=new();
    static void RestoreStage()
    {
        var current=ShellInterop.GetAppWindows();
        foreach(var w in hidden)
            if(current.Any(x=>x.Hwnd==w.Hwnd && x.ProcessId==w.ProcessId && x.IsMinimized))
                ShellInterop.ShowWindow(w.Hwnd,4);
        hidden.Clear();
    }
    static UIElement Stage()
    {
        var p=Stack(Label("تمرکز روی یک برنامه",21),Label("پنجره‌های دیگر همان نمایشگر کوچک می‌شوند. هنگام بستن پنل، پنجره‌های کوچک‌شده برمی‌گردند."),
            Btn("بازگرداندن همه",()=>{RestoreStage();Page(Stage);}));
        foreach(var group in ShellInterop.GetAppWindows().GroupBy(w=>w.ExePath??w.ProcessId.ToString()))
        {
            var buttons=new WrapPanel();
            var first=group.First();
            buttons.Children.Add(Btn("تمرکز",()=>{
                RestoreStage();
                foreach(var other in ShellInterop.GetAppWindows().Where(x=>x.Monitor==first.Monitor && !x.IsMinimized &&
                    !group.Any(a=>a.Hwnd==x.Hwnd)))
                {hidden.Add(other); ShellInterop.ShowWindow(other.Hwnd,6);}
                ShellInterop.Activate(first.Hwnd);
            }));
            foreach(var w in group)
            {
                var b=Btn(w.Title,()=>ShellInterop.Activate(w.Hwnd)); b.MaxWidth=300;buttons.Children.Add(b);
            }
            p.Children.Add(Card(Label(Path.GetFileNameWithoutExtension(group.Key)),buttons));
        }
        return p;
    }
}
