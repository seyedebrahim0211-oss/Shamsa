using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Text.RegularExpressions;
using System.Globalization;
using Shamsa.Desktop.ControlCenter;
using Shamsa.Desktop.Voice;
using System.Windows.Input;

namespace Shamsa.Views;

internal static partial class QuickPanel
{
    static (double At,string Line)[] lyrics=[];
    static string track="";
    static bool tape;
    internal static (double At,string Line)[] ParseLyrics(string text)
    {
        var list=new List<(double At,string Line)>();
        foreach(var line in text.Split('\n'))
        {
            var marks=Regex.Matches(line,@"\[(\d{1,3}):([0-5]\d(?:\.\d{1,3})?)\]");
            if(marks.Count==0)continue;
            var last=marks[marks.Count-1];
            var content=line[(last.Index+last.Length)..].Trim();
            foreach(Match m in marks)list.Add((60*int.Parse(m.Groups[1].Value)+double.Parse(m.Groups[2].Value,CultureInfo.InvariantCulture),content));
        }
        return list.OrderBy(x=>x.At).ToArray();
    }
    static FrameworkElement Player(bool big=false)
    {
        var title=Label("موسیقی",big?24:15);
        var lyric=Label("",big?36:16); lyric.Foreground=Aqua;
        var rotation=new RotateTransform();
        var disc=new Border {Width=116,Height=116,CornerRadius=new CornerRadius(58),BorderBrush=Aqua,BorderThickness=new Thickness(2),
            RenderTransform=rotation,RenderTransformOrigin=new Point(.5,.5),Child=new Border{Width=42,Height=42,
            CornerRadius=new CornerRadius(21),Background=Aqua,Child=new TextBlock{Text="♪",FontSize=22,Foreground=Night,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center}},
            Background=new RadialGradientBrush(new GradientStopCollection{new(Colors.Black,0),new(Colors.SlateGray,.42),new(Colors.Black,.46),
                new(Colors.DarkSlateGray,.66),new(Colors.Black,.7),new(Colors.DarkSlateGray,.9),new(Colors.Black,1)})};
        var cassette=new Border{Width=190,Height=112,Background=Night,CornerRadius=new CornerRadius(12),BorderBrush=Aqua,BorderThickness=new Thickness(2),
            Child=Stack(Label("  A    •    STEREO",12),new TextBlock{Text="◉   ━━━   ◉",FontSize=23,HorizontalAlignment=HorizontalAlignment.Center,Foreground=Aqua},Label("  ▰▰▰▰▰▰▰▰",14))};
        var controls=Row(AsyncBtn("⏮",()=>ControlCenterSystem.MediaCommandAsync("prev")),AsyncBtn("▶ / Ⅱ",()=>ControlCenterSystem.MediaCommandAsync("play")),
            AsyncBtn("⏭",()=>ControlCenterSystem.MediaCommandAsync("next")));
        var p=big?Stack(disc,cassette,title,lyric,controls):Stack(title,lyric,controls);
        bool busy=false;
        async void Tick()
        {
            if(busy)return;
            busy=true;
            try
            {
                var m=await ControlCenterSystem.GetMediaAsync();
                title.Text=m.Has?m.Title+" · "+m.Artist:"پخش‌کنندهٔ ویندوز را باز کنید";
                title.MaxHeight=big?82:45;
                disc.Visibility=tape?Visibility.Collapsed:Visibility.Visible;
                cassette.Visibility=tape?Visibility.Visible:Visibility.Collapsed;
                var position=ControlCenterSystem.Position().TotalSeconds;
                if(m.Playing)rotation.Angle=(rotation.Angle+25)%360;
                lyric.Text=track==m.Title+"\n"+m.Artist?lyrics.LastOrDefault(x=>x.At<=position).Line??"":"";
                lyric.MaxHeight=big?148:45;
            }
            finally{busy=false;}
        }
        Live(p,Tick,big?.5:2);return p;
    }
    static UIElement Music()=>Card(Player(true),Row(Btn("صفحه / کاست",()=>tape=!tape),AsyncBtn("متن هماهنگ LRC",async ()=>{
        var open=new Microsoft.Win32.OpenFileDialog{Filter="Lyrics|*.lrc"};
        if(open.ShowDialog()!=true)return;
        var m=await ControlCenterSystem.GetMediaAsync();
        if(!m.Has || new FileInfo(open.FileName).Length>1_000_000){message.Text="آهنگ را پخش و فایل کوچک‌تر از یک مگابایت انتخاب کنید.";return;}
        lyrics=ParseLyrics(await File.ReadAllTextAsync(open.FileName));track=m.Title+"\n"+m.Artist;
        message.Text=lyrics.Length+" سطر زمان‌دار";
    }),Btn("استندبای",Standby)));
    static Window Full(string name,UIElement content)
    {
        var w=new Window {Title=name,FlowDirection=FlowDirection.RightToLeft,Background=Night,Foreground=Brushes.White,
            WindowStyle=WindowStyle.None,WindowState=WindowState.Maximized,ResizeMode=ResizeMode.NoResize,Content=content};
        w.PreviewKeyDown+=(_,e)=>{if(e.Key==Key.Escape)w.Close();};
        w.Show();return w;
    }
    static void Standby()
    {
        var clock=Label("",88);
        var date=Label("",22);
        Live(clock,()=>{clock.Text=DateTime.Now.ToString("HH:mm");date.Text=VoiceIntents.PersianDate(DateTime.Now);});
        var p=Stack(clock,date,Player(true),Label("Esc  ·  خروج"));
        p.VerticalAlignment=VerticalAlignment.Center;p.HorizontalAlignment=HorizontalAlignment.Center;p.MaxWidth=860;
        Full("استندبای",new Viewbox{Child=p,StretchDirection=StretchDirection.DownOnly});
    }
    internal static FrameworkElement Mini(string kind)
    {
        if(kind=="music")return Player();
        if(kind=="gallery")
        {
            var image=new Image{Height=132,Stretch=Stretch.Uniform};
            int i=0;
            string[] pics=[];
            void Load()
            {
                pics=Directory.Exists(Data.Folder)?Directory.EnumerateFiles(Data.Folder).Where(x=>Path.GetExtension(x).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".bmp").Take(1000).ToArray():[];
                i=0;
            }
            void Advance(){
                if(pics.Length==0)return;
                try{
                    using var stream=File.OpenRead(pics[i++%pics.Length]);
                    var bitmap=new BitmapImage();bitmap.BeginInit();bitmap.CacheOption=BitmapCacheOption.OnLoad;
                    bitmap.DecodePixelWidth=750;bitmap.StreamSource=stream;bitmap.EndInit();image.Source=bitmap;
                }catch(Exception){image.Source=null;}
            }
            try{Load();}catch(IOException){}catch(UnauthorizedAccessException){}
            Live(image,Advance,12);
            return Stack(image,Btn("پوشهٔ عکس",()=>{
                var folder=new Microsoft.Win32.OpenFolderDialog();
                if(folder.ShowDialog()==true){Data.Folder=folder.FolderName;Save();Load();Advance();}
            }));
        }
        var label=Label("",16);
        Live(label,()=>{
            var power=System.Windows.Forms.SystemInformation.PowerStatus;
            label.Text=kind switch{
                "water"=>"آب امروز · "+Glasses+" لیوان",
                "tasks"=>string.Join("\n",Data.Tasks.Where(t=>!t.Done && (t.At==null || t.At.Value.Date<=DateTime.Today)).OrderBy(t=>t.At).Take(3).Select(t=>"○ "+t.Title).DefaultIfEmpty("کاری برای امروز ندارید")),
                _=>power.BatteryLifePercent is >=0 and <=1?$"باتری  {power.BatteryLifePercent:P0}":"برق مستقیم"
            };
        },3);
        label.MaxHeight=96;
        return kind switch { "tasks"=>Stack(label,Btn("برنامه‌ریز",()=>Page(Agenda))),"water"=>Stack(label,Btn("نوشیدم +",Drink)),_=>label };
    }
}
