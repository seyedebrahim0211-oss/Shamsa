using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Shamsa.Services;

namespace Shamsa.Views;

internal sealed class ModelCenter:Window
{
    readonly Dictionary<string,TextBlock> states=new();
    readonly StackPanel rows=new();
    readonly TextBlock info=ToolUi.Label("بررسی وضعیت…",13,ToolUi.Gold);
    readonly Button stop=ToolUi.Button("توقف");
    readonly string vision;
    CancellationTokenSource? job;
    internal static void Open(Window owner,string model="qwen3-vl:4b")=>new ModelCenter(model){Owner=owner}.ShowDialog();
    internal ModelCenter(string model){
        vision=model.Trim();
        ToolUi.Style(this);Title="مرکز مدل‌های هوشمند";Width=820;Height=Math.Min(810,SystemParameters.WorkArea.Height*.94);
        MinWidth=560;WindowStartupLocation=WindowStartupLocation.CenterOwner;
        var root=new DockPanel{Margin=new Thickness(20)};Content=root;
        var footer=new DockPanel{Margin=new Thickness(0,12,0,0)};
        DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);
        stop.Click+=(_,_)=>job?.Cancel();stop.IsEnabled=false;footer.Children.Add(stop);footer.Children.Add(info);
        root.Children.Add(new ScrollViewer{Content=rows,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        rows.Children.Add(ToolUi.Label("مدل‌های هوشمند",23,ToolUi.Text,FontWeights.Bold));
        rows.Children.Add(ToolUi.Label("مدل‌ها روی رایانه نصب می‌شوند. رنگی‌سازی و رفع خش فقط یک دانلود دارند. برای ترمیم چهره مدل عمومی هم لازم است.",13,ToolUi.Muted));
        var buttons=new WrapPanel{Margin=new Thickness(0,12,0,10)};
        buttons.Children.Add(ToolUi.Button("دریافت نصب‌نشده‌ها",true,async(_,_)=>await Work("missing")));
        buttons.Children.Add(ToolUi.Button("بررسی و به‌روزرسانی همه",false,async(_,_)=>await Work("all")));
        buttons.Children.Add(ToolUi.Button("تازه‌سازی وضعیت",false,async(_,_)=>await Work("")));
        rows.Children.Add(buttons);
        void Add(string id,string name,string size){
            var line=new DockPanel();
            var download=ToolUi.Button("دریافت / بررسی",false,async(_,_)=>await Work(id));
            DockPanel.SetDock(download,Dock.Left);line.Children.Add(download);
            var col=new StackPanel();
            col.Children.Add(ToolUi.Label(name+"   ·   "+size,14,ToolUi.Text,FontWeights.SemiBold));
            states[id]=ToolUi.Label("در انتظار بررسی",12,ToolUi.Muted);col.Children.Add(states[id]);line.Children.Add(col);
            var card=ToolUi.Card(line,new Thickness(12,7,12,7));card.Margin=new Thickness(0,0,0,5);rows.Children.Add(card);
        }
        Add("general","افزایش وضوح · Real-ESRGAN","۱۰ مگابایت");
        Add("faces","چهره · GFPGAN و YuNet","۳۴۹ مگابایت");
        Add("bg","حذف پس‌زمینه · U²-Net","۵ مگابایت");
        Add("erase","حذف شیء · LaMa","۲۰۸ مگابایت");
        Add("speech","گفتار فارسی · Vosk","کمتر از ۶۰ مگابایت");
        Add("dust","رنگی کردن و خش · FLUX.2","۲٫۶ گیگابایت");
        Add("fine-detail","جزئیات · Kandinsky","۸٫۱ گیگابایت");
        Add("vision","تحلیل و متن · "+vision,"وابسته به مدل");
        rows.Children.Add(ToolUi.Label("برای رنگی‌سازی، خش و جزئیات حداقل ۱۶ گیگابایت رم و ۴ گیگابایت حافظهٔ اختصاصی گرافیک لازم است. مدل‌های ثابتِ سالم دوباره دانلود نمی‌شوند.",12,ToolUi.Muted));
        Loaded+=async(_,_)=>await Work("");
        Closing+=(_,e)=>{if(job!=null){e.Cancel=true;job.Cancel();}};
    }
    void State(string id,string text,bool ready=false){
        states[id].Text=text;states[id].Foreground=ready?ToolUi.Success:ToolUi.Gold;
    }
    internal static (bool Ready,string Label) ReadState(JsonElement root,string id){
        var item=id is "general" or "fine-detail"?root.GetProperty("models").GetProperty(id.Replace('-','_')):root.GetProperty(id);
        if(item.GetProperty("status").GetString()=="ready")
            return (true,"نصب و آماده"+(item.TryGetProperty("devices",out var device)?" · "+device.GetString():""));
        string reason=item.TryGetProperty("reason",out var r)?r.GetString()??"":"";
        return (false,reason.Contains("no model",StringComparison.OrdinalIgnoreCase)?"نصب نشده":"آماده نیست · سازگاری دستگاه یا فایل را بررسی کنید");
    }
    async Task Work(string action){
        if(job!=null)return;
        using var cts=new CancellationTokenSource();job=cts;var token=cts.Token;
        rows.IsEnabled=false;stop.IsEnabled=true;info.Text="در حال بررسی مدل‌های نصب‌شده…";
        try{
            var ready=new HashSet<string>();
            void Update(string id,bool ok,string? label=null){
                if(ok)ready.Add(id);
                State(id,label??(ok?"نصب و آماده":"نصب نشده"),ok);
            }
            string cli=RePixel.Installed;
            using var engine=File.Exists(cli)?await ModelTransfer.Verified(cli,token):null;
            string[] keys=["general","faces","dust","fine-detail"];
            async Task Scan(){
                try{
                    if(engine==null)throw new IOException();
                    using var data=JsonDocument.Parse(await RePixel.RunAsync(cli,["models","status","--json"],token));
                    foreach(var k in keys){
                        var (ok,s)=ReadState(data.RootElement,k);
                        Update(k,ok,s);
                    }
                }catch(Exception)when(!token.IsCancellationRequested){foreach(var k in keys)State(k,"وضعیت نامشخص · موتور را بررسی کنید");}
            }
            await Scan();
            foreach(bool erase in new[]{false,true}){
                bool ok=await PhotoEngine.Valid(erase,token);
                Update(erase?"erase":"bg",ok,!ok&&File.Exists(PhotoEngine.Model(erase))?"نیازمند ترمیم":null);
            }
            Update("speech",AutoSubtitle.Installed);
            try{
                using var client=new HttpClient(new HttpClientHandler{UseProxy=false,AllowAutoRedirect=false}){Timeout=TimeSpan.FromSeconds(5)};
                using var tags=JsonDocument.Parse(await client.GetStringAsync("http://127.0.0.1:11434/api/tags",token));
                var match=tags.RootElement.GetProperty("models").EnumerateArray().FirstOrDefault(m=>m.GetProperty("name").GetString() is string n&&(n==vision||n==vision+":latest"));
                if(match.ValueKind==JsonValueKind.Undefined)Update("vision",false);
                else Update("vision",true,$"نصب شده · {match.GetProperty("size").GetInt64()/1048576:N0} مگابایت");
            }catch(Exception)when(!token.IsCancellationRequested){State("vision","وضعیت نامشخص · Ollama اجرا نیست یا پاسخ نمی‌دهد");}
            info.Text=$"{ready.Count} از {states.Count} مدل آماده است.";
            if(action=="")return;
            var queue=states.Keys.Where(k=>(action is "missing" or "all"||action==k||action=="faces"&&k=="general")&&
                (!ready.Contains(k)||k=="vision"&&action!="missing")).ToList();
            if(queue.Count==0){info.Text="مدل‌های مورد نظر با نسخهٔ همراه برنامه سازگارند.";return;}
            var terms=new List<string>();
            if(engine!=null)foreach(var k in queue.Where(keys.Contains)){
                string license=await RePixel.RunAsync(cli,["models","terms",k],token);
                if(string.IsNullOrWhiteSpace(license))throw new IOException("شرایط مدل دریافت نشد.");
                terms.Add(license);
            }
            long bytes=queue.Where(keys.Contains).Sum(k=>ModelTransfer.Parts(k).Sum(p=>p.Size))+
                (queue.Contains("erase")?208044816:0)+(queue.Contains("bg")?4574861:0)+(queue.Contains("speech")?62914560:0);
            string summary=$"{queue.Count} مورد · حدود {bytes/1e9:F2} گیگابایت"+(queue.Contains("vision")?" به‌علاوهٔ مدل Ollama":"");
            if(!PhotoRestoreWindow.ConfirmDownload(this,summary,summary+"\n\n"+string.Join("\n\n",terms)))throw new OperationCanceledException();
            int failed=0,done=0;
            foreach(string k in queue){
                token.ThrowIfCancellationRequested();
                void Show(string msg){info.Text=$"{done+failed+1} از {queue.Count} · {msg}";}
                Show("آماده‌سازی "+k);State(k,"در حال دریافت…");states[k].BringIntoView();
                try{
                    switch(k){
                        case "vision":await SmartHub.Prepare(this,vision,token,Show,true);break;
                        case "speech":await Shamsa.Desktop.Voice.VoiceEngine.InstallAsync(token);break;
                        case "bg":case "erase":await PhotoEngine.Fetch(k=="erase",token);break;
                        default:
                            if(engine==null)throw new IOException("موتور ترمیم نصب نیست.");
                            await ModelTransfer.Install(cli,k,Show,token);
                            using(var json=JsonDocument.Parse(await RePixel.RunAsync(cli,["models","status","--json"],token))){
                                var state=ReadState(json.RootElement,k);
                                if(!state.Ready)throw new IOException("دریافت شد ولی مدل روی این دستگاه آماده نیست.");
                            }
                            break;
                    }
                    Update(k,true);done++;
                }catch(Exception e)when(!token.IsCancellationRequested){
                    failed++;State(k,e is OperationCanceledException?"انصراف":e is IOException&&e.Message.Length<145?e.Message:"ناموفق · اتصال، فضای آزاد و سازگاری دستگاه را بررسی کنید.");
                }
            }
            info.Text=$"{done} مورد آماده شد · {failed} مورد تکمیل نشد.";
        }catch(OperationCanceledException){info.Text="متوقف شد. برای ادامه دریافت نصب‌نشده‌ها را بزنید.";}
        catch(Exception e){info.Text=e.Message.Length<180?e.Message:"بررسی مدل‌ها کامل نشد. دوباره تلاش کنید.";}
        finally{job=null;stop.IsEnabled=false;rows.IsEnabled=true;}
    }
}
