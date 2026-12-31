using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Shamsa.Services;

namespace Shamsa.Views;

internal static class SmartHub
{
    internal static readonly string[] Photos=["بررسی کیفیت","عکس‌های مشابه","احیای عکس","احیای گروهی","حذف شیء","حذف پس‌زمینه","جست‌وجوی معنایی","کپشن فارسی"];
    internal static readonly string[] Modes=["افزایش وضوح","ترمیم چهره","کاهش خش","رنگی کردن","بازسازی جزئیات"];
    internal static readonly string[] Events=["گزارش کامل مراسم","تیتر هوشمند","پوستر","کلیپ عکس‌ها","پیاده‌سازی سخنرانی","خلاصه و خبر","ویرایش گروهی","محو حساس","نام‌گذاری محتوایی","آرشیو رویداد و تاریخ","جست‌وجو در محتوا","پیش‌نمایش و ارسال متن","مدیریت مدل‌ها","پیش‌نویس وردپرس","زیرنویس متحرک","طرح مذهبی","تقویم محتوایی","دستیار صوتی","ذخیرهٔ پروژه"];
    static readonly string[] All=[..Photos,..Modes,..Events];
    static readonly string Config=Path.Combine(AppPaths.DataDir,"ai-keys.json");
    static readonly Dictionary<string,int> Keys=new();
    static Func<Task<string[]>>? selected;
    internal static void Init(Func<Task<string[]>> get)
    {
        selected=get;
        try{
            if(!File.Exists(Config))return;
            foreach(var pair in JsonSerializer.Deserialize<Dictionary<string,int>>(File.ReadAllText(Config))??new())
                if(All.Contains(pair.Key)&&pair.Value is >=65 and <=100 && Bind(pair.Key,pair.Value))Keys[pair.Key]=pair.Value;
        }catch(Exception e){AppLog.Warn("AI keys: "+e.Message);}
    }
    static bool Bind(string name,int key)
    {
        var binding=new HotkeyBinding("ai."+Array.IndexOf(All,name),"خدمات هوشمند",name,3,key>90?key-91+48:key);
        return HotkeyRegistry.Register(binding,()=>Application.Current.Dispatcher.InvokeAsync(async()=>{
            try{Launch(name,selected==null?[]:await selected());}catch(Exception e){Notifier.Show(e.Message);}
        })) is HotkeyResult.Ok or HotkeyResult.Disabled;
    }
    internal static void Shortcuts(Window owner)
    {
        var w=new Window{Owner=owner,Title="میان‌برهای هوشمند",Width=520,Height=590,WindowStartupLocation=WindowStartupLocation.CenterOwner};
        ToolUi.Style(w);
        var panel=new StackPanel{Margin=new Thickness(18)};
        w.Content=new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        panel.Children.Add(ToolUi.Label("حرف یا عدد دلخواه را انتخاب کنید. میان‌بر سراسری با Ctrl + Alt کار می‌کند و ابزار را برای انتخاب فعلی باز می‌کند.",14,ToolUi.Gold));
        foreach(var name in All){
            var box=ToolUi.Combo(["غیرفعال",..Enumerable.Range(65,36).Select(k=>"Ctrl + Alt + "+(k<=90?(char)k:(char)(k-91+48)))],Math.Max(0,Keys.GetValueOrDefault(name)-64),165);
            box.FlowDirection=FlowDirection.LeftToRight;
            bool changing=false;
            box.SelectionChanged+=(_,_)=>{
                if(changing)return;
                int old=Keys.GetValueOrDefault(name), next=box.SelectedIndex==0?0:64+box.SelectedIndex;
                try{
                    if(!Bind(name,next))throw new IOException("این میان‌بر قبلاً استفاده شده است.");
                    Keys[name]=next;
                    Directory.CreateDirectory(AppPaths.DataDir);
                    File.WriteAllText(Config+".tmp",JsonSerializer.Serialize(Keys));
                    File.Move(Config+".tmp",Config,true);
                }catch(Exception e){
                    Bind(name,old);Keys[name]=old;changing=true;box.SelectedIndex=Math.Max(0,old-64);changing=false;
                    MessageBox.Show(w,e.Message);
                }
            };
            panel.Children.Add(ToolUi.Row(name,box,225));
        }
        w.ShowDialog();
    }

    internal static DonutFace? Ring(IReadOnlyList<string> files,string page="ai")
    {
        if(files.Count==0)return null;
        bool video=files.Any(f=>Kind(f)==FileKind.Video),sound=files.Any(f=>Kind(f)==FileKind.Audio);
        bool photo=files.Any(RePixel.Supports),doc=files.Any(f=>Path.GetExtension(f).ToLowerInvariant() is ".txt" or ".docx" or ".pdf");
        if(!(photo||video||sound||doc))return null;
        var items=new List<DonutItem>();
        void Add(string glyph,string label,string service)=>items.Add(new(glyph,label,"smart:"+service,service));
        if(page=="ai-edit"){
            Add("✦","حذف شیء",Photos[4]);Add("◧","پس‌زمینه",Photos[5]);Add("▣","حریم خصوصی",Events[7]);
            Add("▤","گروهی",Events[6]);Add("▥","طرح مذهبی",Events[15]);Add("▶","کلیپ",Events[3]);Add("⌕","جست‌وجو",Photos[6]);Add("✎","نام‌گذاری",Events[8]);
        }else{
            if(photo){Add("✦","احیا",Photos[2]);Add("◉","کیفیت",Photos[0]);Add("✎","کپشن",Photos[7]);items.Add(new("☷","ویرایش","ai-edit","ویرایش، کلیپ، حریم خصوصی و جست‌وجو","ai-edit"));}
            if(video||sound){Add("♬","گفتار",Events[4]);if(!photo)Add("▤","زیرنویس",Events[14]);}
            if(video||photo)Add("▤","گزارش",Events[0]);
            if(photo&&!video&&!sound)Add("▦","مشابه",Photos[1]);
            Add("⌕","متن‌یابی",Events[10]);
            if(!photo){Add("✎","نام‌گذاری",Events[8]);Add("◉","دستیار",Events[17]);}
            Add("▥","آرشیو",Events[9]);
        }
        return new DonutFace("هوشمند",items.Take(8).ToList(),page);
    }
    static FileKind Kind(string f)=>FileKinds.FromExtension(Path.GetExtension(f));
    internal static void Launch(string name,string[] files)
    {
        var pics=files.Where(RePixel.Supports).ToArray();
        int mode=Array.IndexOf(Modes,name);
        if(mode>=0||name==Photos[2]||name==Photos[3]){
            if(pics.Length==0){var dlg=new Microsoft.Win32.OpenFileDialog{Multiselect=true,Filter="عکس|*.jpg;*.jpeg;*.png;*.tiff;*.tif;*.webp"};if(dlg.ShowDialog()!=true)return;pics=dlg.FileNames;}
            PhotoRestoreWindow.Open(pics,Math.Max(0,mode));return;
        }
        if(Photos.Contains(name))PhotoStudio.Open(pics,name);
        else new EventStudio(files.Where(File.Exists).ToArray(),name).Show();
    }

    internal static void FocusTool(Window win,Panel panel,string name)
    {
        foreach(UIElement el in panel.Children){
            if(el is Panel inner)FocusTool(win,inner,name);
            if(el is Button b&&b.Content as string==name){
                b.Background=ToolUi.Accent;b.BorderBrush=ToolUi.Gold;
                win.Loaded+=(_,_)=>{b.BringIntoView();b.Focus();};
            }
        }
    }

    internal static string LocalModel(string raw)
    {
        string name=raw.Trim();
        if(name.Length is 0 or >100||name.Contains("cloud",StringComparison.OrdinalIgnoreCase)||name.Contains("..")||name.Contains('/')||
            !name.All(c=>char.IsAsciiLetterOrDigit(c)||"._:-".Contains(c)))throw new IOException("نام مدل محلی را بررسی کنید.");
        return name;
    }
    internal static async Task Prepare(Window owner,string raw,CancellationToken token,Action<string> progress,bool refresh=false)
    {
        string name=LocalModel(raw);
        using var client=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false,UseProxy=false}){BaseAddress=new Uri("http://127.0.0.1:11434/api/"),Timeout=TimeSpan.FromMinutes(90)};
        bool Ask(string text)=>MessageBox.Show(owner,text,"مدل محلی",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes;
        string tags;
        try{tags=await client.GetStringAsync("tags",token);}
        catch(HttpRequestException){
            if(!Ask("موتور محلی در دسترس نیست. نصب یا به‌روزرسانی Ollama از طریق مدیر بستهٔ ویندوز انجام شود؟"))throw new OperationCanceledException();
            string exe=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Microsoft","WindowsApps","winget.exe");
            if(!File.Exists(exe))throw new IOException("مدیر بستهٔ ویندوز (App Installer) در دسترس نیست.");
            progress("در حال آماده‌سازی موتور محلی…");
            using var proc=System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe,"install --id Ollama.Ollama --exact --source winget --interactive"){UseShellExecute=false})!;
            await proc.WaitForExitAsync(token);
            for(int i=0;;i++){
                try{tags=await client.GetStringAsync("tags",token);break;}
                catch(HttpRequestException) when(i<8){await Task.Delay(1500,token);}
                catch(HttpRequestException){throw new IOException("Ollama را از منوی شروع اجرا کنید و دوباره تلاش کنید.");}
            }
        }
        using var doc=JsonDocument.Parse(tags);
        if(!refresh&&doc.RootElement.GetProperty("models").EnumerateArray().Any(x=>x.GetProperty("name").GetString() is string n&&(n==name||n==name+":latest")))return;
        if(!Ask($"دریافت یا به‌روزرسانی {name} ممکن است چند گیگابایت اینترنت مصرف کند. ادامه می‌دهید؟"))throw new OperationCanceledException();
        using var request=new HttpRequestMessage(HttpMethod.Post,"pull"){Content=JsonContent.Create(new{model=name,stream=true})};
        using var res=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,token);
        res.EnsureSuccessStatusCode();
        using var reader=new StreamReader(await res.Content.ReadAsStreamAsync(token));
        while(await reader.ReadLineAsync(token) is string line){
            using var part=JsonDocument.Parse(line);var r=part.RootElement;
            if(r.TryGetProperty("error",out _))throw new IOException("دریافت مدل ناموفق بود. نام و فضای آزاد را بررسی کنید.");
            if(r.GetProperty("status").GetString()=="success"){progress("مدل آماده است.");return;}
            if(r.TryGetProperty("total",out var total)&&total.GetInt64()>0&&r.TryGetProperty("completed",out var done))
                progress($"دریافت مدل · {100*done.GetInt64()/total.GetInt64()}٪");
            else progress("بررسی و آماده‌سازی مدل…");
        }
        throw new IOException("دریافت کامل نشد. دوباره تلاش کنید.");
    }
}
