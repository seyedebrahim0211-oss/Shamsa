using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using System.Text.Json;
using Shamsa.Desktop;
using Shamsa.Desktop.Notifications;
using Shamsa.Recording;
using NAudio.Wave;
using Windows.UI.Notifications.Management;

namespace Shamsa.Views;

internal static partial class QuickPanel
{
    static UIElement Tools()
    {
        var script=Box("متن ارائه",true);
        var amount=Box("عدد");var title=Box("شرح تراکنش");
        var from=Box("USD");from.Text="USD";from.Width=92;
        var to=Box("EUR");to.Text="EUR";to.Width=92;
        var balance=Label("");
        var recent=Label("");
        void Refresh()
        {
            balance.Text=$"ماندهٔ محلی  {Data.Ledger.Sum(t=>t.Amount):N0} تومان";
            recent.Text=string.Join("\n",Data.Ledger.TakeLast(5).Reverse().Select(t=>$"{t.Date:MM/dd}   {t.Title}   {t.Amount:N0}"));
        }
        Refresh();
        decimal Value()
        {
            var raw=string.Concat(amount.Text.Select(c=>char.IsDigit(c)?(char)('0'+char.GetNumericValue(c)):c));
            if(!decimal.TryParse(raw,out var n)||n<=0||n>1_000_000_000_000_000)throw new FormatException("مبلغ معتبر وارد کنید");
            return n;
        }
        void Log(int sign)
        {
            Data.Ledger.Add(new(DateTime.Now,title.Text,Value()*sign));Save();amount.Clear();title.Clear();Refresh();
        }
        var notice=Label("");notice.TextWrapping=TextWrapping.NoWrap;notice.TextTrimming=TextTrimming.CharacterEllipsis;
        bool windows=false,busy=false;
        var privacy=new CheckBox{Content="پنهان کردن متن اعلان",IsChecked=true,Foreground=Brushes.White,Margin=new Thickness(5)};
        privacy.Click+=(_,_)=>notice.Text="";
        async void UpdateNotice()
        {
            if(busy)return;
            busy=true;
            try
            {
                if(windows)
                {
                    var all=await UserNotificationListener.Current.GetNotificationsAsync(Windows.UI.Notifications.NotificationKinds.Toast);
                    var last=all.OrderByDescending(x=>x.CreationTime).FirstOrDefault();
                    if(last==null){notice.Text="اعلانی نیست";return;}
                    notice.Text=last.AppInfo.DisplayInfo.DisplayName;
                    if(privacy.IsChecked!=true)notice.Text+=" · "+string.Join(" ",last.Notification.Visual.Bindings.SelectMany(b=>b.GetTextElements()).Select(t=>t.Text)).ReplaceLineEndings(" ");
                }
                else
                {
                    var item=NotificationLog.Items().FirstOrDefault();
                    notice.Text=item==null?"اعلانی نیست":privacy.IsChecked==true?"نگارخانه · اعلان جدید":(item.Title+" · "+item.Body).ReplaceLineEndings(" ");
                }
            }
            catch(Exception){windows=false;message.Text="خواندن اعلان‌های ویندوز در این نصب در دسترس نیست.";}
            finally{busy=false;}
        }
        Live(notice,UpdateNotice,4);
        return Stack(Card(Row(Btn("اسکرین‌شات",()=>RecorderFeature.TakeScreenshot()),Btn("رنگ‌بردار",PickColor),
            Btn("یادداشت صوتی",Memo),Btn("تصویر زمینه",()=>DesktopFeature.ShowStudio("personalize")),
            Btn("آیکون‌های شیشه‌ای",()=>DesktopFeature.ShowStudio("apps")))),
            Card(Label("آخرین اعلان",18),notice,privacy,AsyncBtn("دریافت اعلان‌های ویندوز در این صفحه",async()=>{
                try {windows=await UserNotificationListener.Current.RequestAccessAsync()==UserNotificationListenerAccessStatus.Allowed;}
                catch(Exception){windows=false;}
                if(!windows)message.Text="ویندوز مجوز نداد. فقط اعلان‌های نگارخانه نمایش داده می‌شوند.";
                UpdateNotice();
            })),
            Card(Label("تله‌پرامپتر",18),script,Btn("شروع ارائه",()=>{if(script.Text.Trim().Length>0)Prompt(script.Text);})),
            Card(Label("دخل و خرج محلی · تومان",18),balance,Label("مبلغ"),amount,Label("شرح"),title,
                Row(Btn("درآمد",()=>Log(1)),Btn("هزینه",()=>Log(-1)),Btn("برگشت آخرین ثبت",()=>{
                    if(Data.Ledger.Count>0 && MessageBox.Show("آخرین ثبت حذف شود؟","دفتر محلی",MessageBoxButton.YesNo)==MessageBoxResult.Yes)
                    {Data.Ledger.RemoveAt(Data.Ledger.Count-1);Save();Refresh();}
                })),recent,Label("تبدیل ارز · مبلغ بالا و کدهای سه‌حرفی مبدا و مقصد"),
                Row(from,to,AsyncBtn("نرخ Frankfurter",async()=>{
                    var n=Value();var a=from.Text.Trim().ToUpperInvariant();var b=to.Text.Trim().ToUpperInvariant();
                    if(a.Length!=3||b.Length!=3||!(a+b).All(char.IsAsciiLetter))return;
                    using var doc=JsonDocument.Parse(await http.GetStringAsync($"https://api.frankfurter.dev/v1/latest?base={a}&symbols={b}"));
                    var root=doc.RootElement;
                    message.Text=$"{n} {a} = {root.GetProperty("rates").GetProperty(b).GetDecimal()*n:N3} {b}  ·  {root.GetProperty("date").GetString()}";
                }))));
    }

    static void Prompt(string script)
    {
        var text=Label(script,48);text.Margin=new Thickness(70,170,70,260);
        var scroll=new ScrollViewer {Content=text,VerticalScrollBarVisibility=ScrollBarVisibility.Hidden};
        var speed=new Slider {Minimum=5,Maximum=200,Value=42,Width=155,VerticalAlignment=VerticalAlignment.Center};
        bool play=true;
        var header=Row(Btn("مکث / ادامه",()=>play=!play),Btn("از اول",()=>scroll.ScrollToTop()),
            Btn("آینه",()=>text.LayoutTransform=new ScaleTransform(text.LayoutTransform is ScaleTransform t && t.ScaleX<0?1:-1,1)),
            Btn("+",()=>text.FontSize=Math.Min(text.FontSize+4,100)),Btn("−",()=>text.FontSize=Math.Max(20,text.FontSize-4)),speed,Label("Esc · خروج"));
        var dock=new DockPanel();DockPanel.SetDock(header,Dock.Top);dock.Children.Add(header);dock.Children.Add(scroll);
        var w=Full("تله‌پرامپتر",dock);
        var frame=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(25)};
        frame.Tick+=(_,_)=>{if(play)scroll.ScrollToVerticalOffset(scroll.VerticalOffset+speed.Value*.025);};
        frame.Start();w.Closed+=(_,_)=>frame.Stop();
    }

    static void PickColor()
    {
        var color=Label("",17);
        var zoom=new Image{Width=150,Height=150};
        RenderOptions.SetBitmapScalingMode(zoom,BitmapScalingMode.NearestNeighbor);
        var w=new Window{Title="Enter · کپی رنگ",Width=215,Height=280,Background=Night,Topmost=true,Content=Stack(zoom,color)};
        Live(color,()=>{
            var pt=System.Windows.Forms.Cursor.Position;
            using var bmp=new System.Drawing.Bitmap(15,15);
            using(var g=System.Drawing.Graphics.FromImage(bmp))g.CopyFromScreen(pt.X-7,pt.Y-7,0,0,bmp.Size);
            var pixel=bmp.GetPixel(7,7);
            color.Text=$"#{pixel.R:X2}{pixel.G:X2}{pixel.B:X2}";
            using var bytes=new MemoryStream();bmp.Save(bytes,System.Drawing.Imaging.ImageFormat.Png);bytes.Position=0;
            var img=new System.Windows.Media.Imaging.BitmapImage();img.BeginInit();img.CacheOption=System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
            img.StreamSource=bytes;img.EndInit();zoom.Source=img;
        },.09);
        w.KeyDown+=(_,e)=>{if(e.Key==Key.Enter && color.Text.Length>0){Shamsa.Services.ShellActions.TrySetClipboardText(color.Text);w.Close();}else if(e.Key==Key.Escape)w.Close();};
        w.Show();
    }
    static void Memo()
    {
        var file=new Microsoft.Win32.SaveFileDialog{Filter="Wave|*.wav",FileName=$"Memo-{DateTime.Now:yyyyMMdd-HHmmss}.wav"};
        if(file.ShowDialog()!=true)return;
        var mic=new WaveInEvent{WaveFormat=new WaveFormat(44100,1)};
        WaveFileWriter? writer=null;
        var w=new Window{Title="ضبط یادداشت",Width=320,Height=155,Background=Night,Topmost=true};
        w.Content=Stack(Label("●  میکروفون در حال ضبط"),Btn("پایان و ذخیره",w.Close));
        var sync=new object();
        try{
            writer=new WaveFileWriter(file.FileName,mic.WaveFormat);
            mic.DataAvailable+=(_,e)=>{try{lock(sync)writer?.Write(e.Buffer,0,e.BytesRecorded);}catch(IOException){w.Dispatcher.BeginInvoke(()=>w.Close());}};
            mic.RecordingStopped+=(_,e)=>{
                lock(sync){writer?.Dispose();writer=null;}
                mic.Dispose();
                if(w.IsVisible)w.Close();
                message.Text=e.Exception?.Message??file.FileName;
            };
            w.Closed+=(_,_)=>{if(writer!=null)mic.StopRecording();};
            mic.StartRecording();w.Show();
        }catch{writer?.Dispose();mic.Dispose();throw;}
    }
}
