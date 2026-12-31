using System.Globalization;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using NAudio.Wave;
using Shamsa.Services;

namespace Shamsa.Views;

internal sealed partial class EventStudio
{
    readonly TextBox site=ToolUi.Input("https://",230), user=ToolUi.Input("",130);
    readonly PasswordBox password=new(){Width=170,Padding=new Thickness(6)};
    readonly ComboBox motion=ToolUi.Combo(["ظهور نرم","حرکت از پایین","تأکید طلایی"],0,155);
    readonly ComboBox motif=ToolUi.Combo(["محراب فیروزه‌ای","سوگ محرم","جشن طلایی"],0,170);
    void PublishPanel(){
        Label("وردپرس · آدرس سایت، نام کاربری و رمز برنامه");
        site.FlowDirection=FlowDirection.LeftToRight;
        Row(site,user,password,Action("پیش‌نویس وردپرس",WordPress,true));
        Row(ToolUi.Label("عنوان خبر را در صفحهٔ مراسم بنویسید. عکس انتخاب‌شده شاخص و سایر عکس‌ها گالری می‌شوند. حداکثر ۱۲ عکس."));
    }
    async Task WordPress(){
        if(!Uri.TryCreate(site.Text.Trim().TrimEnd('/')+"/",UriKind.Absolute,out var root)||root.Scheme!="https"||
            root.UserInfo!=""||root.Fragment!=""||root.Query!=""||user.Text.Trim()==""||user.Text.Contains(':')||password.Password.Length==0)
            throw new IOException("آدرس HTTPS سایت، نام کاربری و رمز برنامهٔ وردپرس لازم است.");
        string headline=title.Text.Trim(),copy=result.Text.Trim();
        if(headline==""||copy=="")throw new IOException("عنوان مراسم و متن خبر لازم است.");
        var photos=files.Where(RePixel.Supports).OrderByDescending(f=>f==list.SelectedItem as string).ToArray();
        if(photos.Length>12)throw new IOException("حداکثر ۱۲ عکس انتخاب کنید.");
        var names=string.Join("\n",photos.Select((p,i)=>(i==0?"شاخص · ":"")+Path.GetFileName(p)));
        if(!Confirm($"ثبت پیش‌نویس در {root.IdnHost}{root.AbsolutePath}\n{headline}\n{copy[..Math.Min(300,copy.Length)]}\n{names}\nرسانه‌ها ممکن است پیش از انتشار هم عمومی باشند. ادامه می‌دهید؟"))return;
        using var http=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false}){
            BaseAddress=new Uri(root,"wp-json/wp/v2/"),MaxResponseContentBufferSize=4194304};
        http.DefaultRequestHeaders.Authorization=new("Basic",Convert.ToBase64String(Encoding.UTF8.GetBytes(user.Text.Trim()+":"+password.Password)));
        password.Clear();
        var ids=new List<int>();
        async Task<int> Post(string path,HttpContent data){
            using var response=await http.PostAsync(path,data,Token);
            if(!response.IsSuccessStatusCode)throw new IOException($"خطای وردپرس {(int)response.StatusCode}");
            using var doc=JsonDocument.Parse(await response.Content.ReadAsStringAsync(Token));
            int id=doc.RootElement.GetProperty("id").GetInt32();
            if(id<=0||path=="posts"&&doc.RootElement.GetProperty("status").GetString()!="draft")throw new IOException("پاسخ غیرمنتظرهٔ سایت");
            return id;
        }
        try{
            foreach(string path in photos){
                status.Text=$"بارگذاری عکس {ids.Count+1} از {photos.Length}";
                var bytes=await Task.Run(()=>{
                    var frame=PhotoStats.Read(path,1600);
                    var jpeg=new JpegBitmapEncoder{QualityLevel=87};
                    jpeg.Frames.Add(BitmapFrame.Create(frame));
                    using var target=new MemoryStream();jpeg.Save(target);return target.ToArray();
                },Token);
                using var media=new MultipartFormDataContent();
                var part=new ByteArrayContent(bytes);part.Headers.ContentType=new("image/jpeg");
                media.Add(part,"file",$"event-{Guid.NewGuid():N}.jpg");
                ids.Add(await Post("media",media));
            }
            string Html(string text)=>System.Net.WebUtility.HtmlEncode(text).Replace("[","&#91;").Replace("]","&#93;");
            string content="<p>"+Html(copy).Replace("\n","<br>")+"</p>";
            if(ids.Count>1)content+="\n[gallery ids=\""+string.Join(",",ids.Skip(1))+"\"]";
            using var post=JsonContent.Create(new{title=Html(headline),content,status="draft",featured_media=ids.FirstOrDefault()});
            var number=await Post("posts",post);
            status.Text=$"پیش‌نویس {number} در {root.IdnHost} ثبت شد.";
        }catch(Exception e){
            throw new IOException($"ثبت تأیید نشد. پیش از تلاش مجدد پیش‌نویس‌ها و رسانه‌ها را بررسی کنید. {ids.Count} بارگذاری تأیید شد. "+(e is IOException?e.Message:""));
        }
    }

    async Task SpeechReady(){
        if(!AutoSubtitle.Installed){
            if(!Confirm("مدل گفتار فارسی دریافت شود؟"))throw new OperationCanceledException();
            await AutoSubtitle.InstallAsync();
        }
        Token.ThrowIfCancellationRequested();
    }
    async Task Animated(){
        if(list.SelectedItem is not string f||Kind(f) is not (FileKind.Video or FileKind.Audio))throw new IOException("یک فیلم یا صوت را در فهرست انتخاب کنید.");
        await SpeechReady();
        if(!FfmpegManager.IsAvailable()){
            if(!Confirm("برای استخراج صدا FFmpeg دریافت شود؟"))throw new OperationCanceledException();
            var download=await FfmpegManager.DownloadFfmpegAsync(null,Token);
            if(!download.Success)throw new IOException(download.Message);
        }
        using var tmp=new Scratch();
        string pcm=Path.Combine(tmp.Dir,"speech.raw");
        var extraction=await AutoSubtitle.ExtractAsync(Ffmpeg,f,pcm,null,Token,0);
        if(!extraction.Ok)throw new IOException(extraction.Error);
        var cues=await Task.Run(()=>{using var s=File.OpenRead(pcm);return AutoSubtitle.BuildCues(AutoSubtitle.Listen(s,null,Token));},Token);
        if(cues.Count==0)throw new IOException("گفتاری تشخیص داده نشد.");
        string path=Path.Combine(Sub("captions"),"fa");
        await File.WriteAllTextAsync(path+".srt",AutoSubtitle.ToSrt(cues),Encoding.UTF8,Token);
        var ass=new StringBuilder("""
[Script Info]
ScriptType: v4.00+
PlayResX: 1920
PlayResY: 1080
WrapStyle: 0

[V4+ Styles]
Format: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding
Style: Fa,Tahoma,62,&H00FFFFFF,&H000000FF,&H00130F0F,&H80000000,-1,0,0,0,100,100,0,0,1,3,2,2,100,100,96,1

[Events]
Format: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text
""").AppendLine();
        string effect=motion.SelectedIndex switch{1=>@"{\move(960,1060,960,980,0,220)\fad(100,100)}",2=>@"{\c&H44CEFF&\fscx85\fscy85\t(0,200,\fscx100\fscy100)}",_=>@"{\fad(180,140)}"};
        string Stamp(double seconds){var t=TimeSpan.FromSeconds(seconds);return FormattableString.Invariant($"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}.{t.Milliseconds/10:00}");}
        foreach(var cue in cues){
            string line=cue.Text.Replace("{","").Replace("}","").Replace("\\","").Replace("\r","").Replace("\n",@"\N");
            ass.AppendLine($"Dialogue: 0,{Stamp(cue.Start)},{Stamp(cue.End)},Fa,,0,0,0,,{effect}‏{line}");
        }
        await File.WriteAllTextAsync(path+".ass",ass.ToString(),Encoding.UTF8,Token);
        ShellActions.RevealInExplorer(path+".ass");status.Text="زمان‌بندی SRT و نسخهٔ متحرک ASS آماده‌اند.";
    }
    async Task Voice(){
        await SpeechReady();
        using var audio=new MemoryStream();
        using var mic=new WaveInEvent{WaveFormat=new WaveFormat(16000,16,1)};
        var stopped=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        mic.DataAvailable+=(_,a)=>audio.Write(a.Buffer,0,a.BytesRecorded);
        mic.RecordingStopped+=(_,e)=>{if(e.Exception!=null)stopped.TrySetException(e.Exception);else stopped.TrySetResult();};
        mic.StartRecording();
        try{for(int i=6;i>0;i--){status.Text=$"در حال شنیدن · {i} ثانیه";await Task.Delay(1000,Token);}}
        finally{mic.StopRecording();await stopped.Task.WaitAsync(TimeSpan.FromSeconds(4));}
        audio.Position=0;
        var command=await Task.Run(()=>string.Join(" ",AutoSubtitle.Listen(audio,null,Token).Select(x=>x.Text)),Token);
        var words=command.Replace(" ","").Replace("‌","").Replace('ي','ی');
        string label=words.Contains("ایتا")?"آماده‌سازی عکس‌ها برای ایتا":words.Contains("پوستر")?"پوستر":words.Contains("کلیپ")?"کلیپ عکس‌ها":words.Contains("زیرنویس")?"زیرنویس متحرک":words.Contains("گزارش")?"گزارش کامل مراسم":"";
        if(label=="")throw new IOException("فرمان شناخته نشد · "+command);
        if(!Confirm($"«{command}»\n{label} برای انتخاب فعلی؟"))throw new OperationCanceledException();
        if(words.Contains("ایتا")){
            network.SelectedIndex=1;width.SelectedIndex=1;
            await Batch(false);status.Text="نسخه‌های مناسب ایتا آماده شد. چیزی ارسال نشد.";
        }else if(label=="زیرنویس متحرک")await Animated();
        else {SmartHub.Launch(label,files);status.Text="ابزار انتخابی باز شد.";}
    }

    static readonly PersianCalendar Solar=new();
    static string DateLabel(DateTime day)=>$"{Solar.GetYear(day)}/{Solar.GetMonth(day):00}/{Solar.GetDayOfMonth(day):00}";
    internal static string Occasion(DateTime day,int shift){
        var moon=new HijriCalendar{HijriAdjustment=shift};
        int m=moon.GetMonth(day),d=moon.GetDayOfMonth(day);
        string solar=(Solar.GetMonth(day),Solar.GetDayOfMonth(day)) switch{
            (1,1)=>"نوروز",(1,12)=>"روز جمهوری اسلامی",(1,13)=>"روز طبیعت",(2,12)=>"روز معلم",
            (2,25)=>"بزرگداشت فردوسی",(3,14)=>"رحلت امام خمینی",(3,15)=>"قیام خرداد",(4,14)=>"روز قلم",
            (6,31)=>"آغاز هفتهٔ دفاع مقدس",(7,1)=>"آغاز مهر",(7,20)=>"روز حافظ",(8,13)=>"روز دانش‌آموز",
            (8,24)=>"روز کتاب",(9,16)=>"روز دانشجو",(9,30)=>"یلدا",(11,12)=>"آغاز دههٔ فجر",(11,22)=>"پیروزی انقلاب",_=>""};
        string lunar=(m,d) switch{
            (1,1)=>"آغاز محرم",(1,9)=>"تاسوعا",(1,10)=>"عاشورا",(2,20)=>"اربعین",(2,28)=>"رحلت پیامبر",
            (3,17)=>"میلاد پیامبر",(6,20)=>"میلاد حضرت زهرا",(7,13)=>"میلاد امام علی",(7,27)=>"مبعث",
            (8,3)=>"میلاد امام حسین",(8,15)=>"نیمهٔ شعبان",(9,1)=>"آغاز رمضان",(9,15)=>"میلاد امام حسن",
            (9,21)=>"شهادت امام علی",(10,1)=>"عید فطر",(11,11)=>"میلاد امام رضا",(12,9)=>"عرفه",(12,10)=>"عید قربان",(12,18)=>"غدیر",_=>""};
        return $"{DateLabel(day)} شمسی · {moon.GetYear(day)}/{m:00}/{d:00} قمری · {solar} {lunar}".Trim();
    }
    sealed record Project(string Name,string People,DateTime Start,DateTime End,string Stage,string Notes);
    static string Projects=>Path.Combine(AppPaths.DataDir,"ArtProjects");
    void Planner(){
        var day=new DatePicker{SelectedDate=DateTime.Today,Width=150};
        var shift=ToolUi.Combo(["۲−","۱−","۰","۱+","۲+"],2,75);
        var calendar=new ListBox{Height=135,Background=ToolUi.SurfaceHi,Foreground=ToolUi.Text};
        void Refresh(){
            var start=day.SelectedDate??DateTime.Today;
            if(start.Year is <1900 or >9900)return;
            var dates=Enumerable.Range(0,366).Select(i=>Occasion(start.AddDays(i),shift.SelectedIndex-2)).ToArray();
            calendar.ItemsSource=dates.Where((s,i)=>i==0||!s.EndsWith('·')).ToList();calendar.SelectedIndex=0;
        }
        day.SelectedDateChanged+=(_,_)=>Refresh();shift.SelectionChanged+=(_,_)=>Refresh();Refresh();
        Label("مناسبت‌های منتخب یک سال آینده · تاریخ قمری محاسباتی است");
        Row(ToolUi.Label("از "),day,ToolUi.Label(" اصلاح روز قمری "),shift,Action("تقویم محتوایی",async()=>{
            string item=calendar.SelectedItem as string??throw new IOException("یک روز انتخاب کنید.");
            await SmartHub.Prepare(this,model.Text,Token,x=>status.Text=x);
            result.Text=await Generate("برای این روز و موضوع، سه ایدهٔ فرهنگی، قالب مناسب، تیتر و برنامهٔ انتشار از سه روز قبل بده. مناسبت تازه نساز. "+item+" "+title.Text);
        },true));
        body.Children.Add(calendar);
        Label("پروژه‌های هنری · آرشیو محلی");
        var saved=new ComboBox{Width=260};
        var name=ToolUi.Input("",230);var people=ToolUi.Input("",270);var notes=ToolUi.Input("",420);
        var from=new DatePicker{SelectedDate=DateTime.Today,Width=150};var until=new DatePicker{SelectedDate=DateTime.Today.AddDays(7),Width=150};
        var stage=ToolUi.Combo(["برنامه‌ریزی","در حال اجرا","تحویل شده","متوقف"],0,155);
        string? active=null,version=null;
        List<string> dirs=[];
        void Reload(){
            dirs=Directory.Exists(Projects)?Directory.GetDirectories(Projects).Where(p=>File.Exists(Path.Combine(p,"info.json"))).OrderByDescending(p=>File.GetLastWriteTimeUtc(Path.Combine(p,"info.json"))).ToList():[];
            saved.ItemsSource=new[]{"پروژهٔ تازه"}.Concat(dirs.Select(x=>Path.GetFileName(x))).ToList();saved.SelectedIndex=0;
        }
        saved.SelectionChanged+=(_,_)=>{
            active=null;version=null;
            if(saved.SelectedIndex<0)return;
            try{
                if(saved.SelectedIndex==0){name.Clear();people.Clear();notes.Clear();stage.SelectedIndex=0;from.SelectedDate=DateTime.Today;until.SelectedDate=DateTime.Today.AddDays(7);return;}
                var path=dirs[saved.SelectedIndex-1];
                var json=File.ReadAllText(Path.Combine(path,"info.json"));
                var p=JsonSerializer.Deserialize<Project>(json)??throw new IOException();
                name.Text=p.Name;people.Text=p.People;notes.Text=p.Notes;stage.SelectedItem=p.Stage;from.SelectedDate=p.Start;until.SelectedDate=p.End;
                active=path;version=json;
            }catch{status.Text="پروژه خوانده نشد.";}
        };
        try{Reload();}catch(IOException){status.Text="پوشهٔ پروژه در دسترس نیست.";}catch(UnauthorizedAccessException){status.Text="دسترسی به آرشیو ممکن نیست.";}
        Row(saved,Action("باز کردن آرشیو",()=>{ShellActions.OpenPath(active??throw new IOException("پروژهٔ ذخیره‌شده را انتخاب کنید."));return Task.CompletedTask;}));
        Row(ToolUi.Label("عنوان "),name,ToolUi.Label(" عوامل و نقش‌ها "),people);
        Row(ToolUi.Label("شروع "),from,ToolUi.Label(" پایان "),until,stage);
        Row(ToolUi.Label("عملکرد و تحویل‌ها "),notes);
        var copy=new CheckBox{Content="کپی آثار انتخابی در آرشیو",Foreground=ToolUi.Text,VerticalAlignment=VerticalAlignment.Center};
        Row(copy,Action("ذخیرهٔ پروژه",async()=>{
            if(name.Text.Trim()==""||from.SelectedDate is not DateTime start||until.SelectedDate is not DateTime end||start>end||start.Year<1900)
                throw new IOException("عنوان و بازهٔ زمانی معتبر لازم است.");
            var p=new Project(name.Text.Trim(),people.Text,start,end,stage.Text,notes.Text);
            var path=active??Path.Combine(Projects,Clean(p.Name)+"-"+Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(path);
            string file=Path.Combine(path,"info.json");
            if(active!=null&&File.ReadAllText(file)!=version)throw new IOException("پروژه تغییر کرده است. آن را دوباره باز کنید.");
            string temp=file+Guid.NewGuid().ToString("N");
            File.WriteAllText(temp,JsonSerializer.Serialize(p));File.Move(temp,file,true);
            bool archive=copy.IsChecked==true;copy.IsChecked=false;
            Reload();saved.SelectedIndex=dirs.IndexOf(path)+1;
            if(archive&&files.Length>0){
                string target=Directory.CreateDirectory(Path.Combine(path,"works-"+Guid.NewGuid().ToString("N")[..8])).FullName;
                int n=0;
                foreach(var f in files){
                    Token.ThrowIfCancellationRequested();
                    string dest=Path.Combine(target,++n+"-"+Path.GetFileName(f));
                    try{using var input=File.OpenRead(f);using var output=new FileStream(dest,FileMode.CreateNew);
                        await input.CopyToAsync(output,Token);}
                    catch{File.Delete(dest);throw;}
                }
            }
            status.Text="پروژه ذخیره شد.";
        },true),Action("گزارش عملکرد",()=>{
            var path=active??throw new IOException("ابتدا پروژه را ذخیره کنید.");
            var p=JsonSerializer.Deserialize<Project>(version!)!;
            var works=Directory.GetDirectories(path,"works-*").SelectMany(x=>Directory.GetFiles(x)).ToList();
            result.Text=$"{p.Name} · {p.Stage}\nعوامل اجرایی · {p.People}\n{DateLabel(p.Start)} تا {DateLabel(p.End)} · {(p.End-p.Start).Days+1} روز\n{(DateTime.Today>p.End&&p.Stage!="تحویل شده"?"مهلت گذشته":"")}\n{p.Notes}\n{works.Count} اثر\n"+string.Join("\n",works.GroupBy(Path.GetExtension).Select(g=>$"{g.Key} · {g.Count()}"));
            string output=Path.Combine(path,"report-"+Guid.NewGuid().ToString("N")[..8]+".txt");File.WriteAllText(output,result.Text);ShellActions.RevealInExplorer(output);return Task.CompletedTask;
        }));
    }
}
