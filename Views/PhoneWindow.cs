using System.Net;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using QRCoder;
using Shamsa.Services;

namespace Shamsa.Views;

internal sealed class PhoneWindow : Window
{
    readonly ComboBox networks = new() { FlowDirection=FlowDirection.LeftToRight };
    readonly TextBox url = new() { IsReadOnly=true, FlowDirection=FlowDirection.LeftToRight, TextWrapping=TextWrapping.Wrap };
    readonly Image qr = new() { Width=230, Height=230, Margin=new Thickness(10) };
    readonly TextBlock status = new() { TextWrapping=TextWrapping.Wrap };
    readonly Button begin = new() { Content="ساخت کد اتصال" };
    readonly DispatcherTimer timer = new() { Interval=TimeSpan.FromMinutes(15) };
    PhoneSession? session;
    bool closed;

    public PhoneWindow(string[] paths)
    {
        Title="انتقال محلی نگارخانه";
        Width=446; Height=680; WindowStartupLocation=WindowStartupLocation.CenterScreen;
        Background=new SolidColorBrush(Color.FromRgb(14,29,53)); Foreground=Brushes.White;
        FlowDirection=FlowDirection.RightToLeft;
        var panel=new StackPanel { Margin=new Thickness(24) };
        Content=new ScrollViewer { Content=panel, VerticalScrollBarVisibility=ScrollBarVisibility.Auto };
        bool receive=paths.Length==0;
        var copy=new Button { Content="کپی لینک" };
        var done=new Button { Content="پایان انتقال" };
        panel.Children.Add(new TextBlock { Text=receive?"دریافت از گوشی":"ارسال به گوشی  ·  "+ paths.Length+" فایل",FontSize=23,FontWeight=FontWeights.Bold });
        panel.Children.Add(new TextBlock { Text="گوشی و رایانه را به یک وای‌فای مطمئن وصل کنید و کد را اسکن کنید. انتقال HTTP رمزگذاری نشده است. هرکس لینک را داشته باشد تا ۱۵ دقیقه یا بستن پنجره دسترسی دارد.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,12,0,10) });
        panel.Children.Add(networks);
        panel.Children.Add(begin);
        panel.Children.Add(qr);
        panel.Children.Add(url);
        panel.Children.Add(status);
        var buttons=new WrapPanel();
        buttons.Children.Add(copy); buttons.Children.Add(done); panel.Children.Add(buttons);
        foreach (var b in new[]{begin,copy,done}) { b.Padding=new Thickness(14,6,14,6); b.Margin=new Thickness(3,6,3,6); }
        done.Click+=(_,_)=>Close();
        copy.Click+=(_,_)=> { if(url.Text.Length>0) status.Text=ShellActions.TrySetClipboardText(url.Text)?"لینک کپی شد":"کپی نشد"; };
        timer.Tick+=(_,_)=>Close();
        Closed+=async (_,_)=>{ closed=true; timer.Stop(); await End(); };
        async Task End()
        {
            var old=session; session=null;
            if(old!=null) try { await old.DisposeAsync(); } catch(Exception) { status.Text="خطا در توقف ارتباط"; }
        }
        async Task Connect()
        {
            if(networks.SelectedItem is not IPAddress host || closed) return;
            begin.IsEnabled=networks.IsEnabled=false;
            qr.Source=null; url.Clear(); timer.Stop();
            try
            {
                await End();
                if(closed)return;
                if(paths.Any(p=>!File.Exists(p))) throw new IOException("فقط فایل موجود را انتخاب کنید. پوشه را ابتدا ZIP کنید.");
                var next=new PhoneSession(host,paths, receive ? (name,size)=>Dispatcher.InvokeAsync<string?>(()=>
                {
                    if(closed || session==null)return null;
                    var save=new Microsoft.Win32.SaveFileDialog { Title=$"دریافت از گوشی · {size:N0} بایت · نام تازه انتخاب کنید",FileName=name+".download",AddExtension=false };
                    return save.ShowDialog(this)==true && !File.Exists(save.FileName)?save.FileName:null;
                }).Task : null);
                session=next;
                await next.Start();
                if(closed)return;
                using var generator=new QRCodeGenerator();
                using var data=generator.CreateQrCode(next.Link, QRCodeGenerator.ECCLevel.M);
                using var code=new PngByteQRCode(data);
                using var stream=new MemoryStream(code.GetGraphic(8));
                var bitmap=new BitmapImage();
                bitmap.BeginInit(); bitmap.CacheOption=BitmapCacheOption.OnLoad; bitmap.StreamSource=stream; bitmap.EndInit();
                qr.Source=bitmap; url.Text=next.Link;
                status.Text=receive?"برای دریافت، محل ذخیره را تأیید کنید. پسوند احتیاطی ‎.download را فقط برای فایل مطمئن بردارید.":"تا پایان دانلود این پنجره را باز نگه دارید.";
                timer.Start();
            }
            catch(Exception ex){ await End(); status.Text="اتصال برقرار نشد. "+ex.Message; }
            finally { begin.IsEnabled=networks.IsEnabled=true; }
        }
        begin.Click+=async (_,_)=>await Connect();
        Loaded+=async (_,_)=>{
            try {
                networks.ItemsSource=PhoneSession.Addresses();
                networks.SelectedIndex=0;
                if(networks.SelectedItem==null) status.Text="شبکهٔ خصوصی IPv4 پیدا نشد. پس از اتصال دوباره پنجره را باز کنید.";
                else await Connect();
            } catch(Exception ex){ status.Text=ex.Message; }
        };
    }

    public static void Pick()
    {
        var open=new Microsoft.Win32.OpenFileDialog { Multiselect=true };
        if(open.ShowDialog()==true)new PhoneWindow(open.FileNames).Show();
    }
}
