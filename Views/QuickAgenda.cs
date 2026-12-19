using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Shamsa.Desktop.Smart.Modes;

namespace Shamsa.Views;

internal static partial class QuickPanel
{
    internal record Entry(string Title, DateTime? At=null, bool Done=false);
    record Money(DateTime Date,string Title,decimal Amount);
    sealed class Journal
    {
        public List<Entry> Tasks { get; set; } = new();
        public List<Money> Ledger { get; set; } = new();
        public DateTime Day { get; set; }
        public int Glasses { get; set; }
        public string Folder { get; set; }="";
        public int WaterMinutes { get; set; }
    }

    static string JournalFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Shamsa","quick.json");
    static Journal? journal;
    static Journal Data => journal ??= File.Exists(JournalFile)
        ? JsonSerializer.Deserialize<Journal>(File.ReadAllText(JournalFile)) ?? new() : new();
    static void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(JournalFile)!);
        File.WriteAllText(JournalFile+".tmp",JsonSerializer.Serialize(Data));
        File.Move(JournalFile+".tmp",JournalFile,true);
    }
    static int Glasses=>Data.Day==DateTime.Today?Data.Glasses:0;
    static void Drink(){Data.Glasses=Glasses+1; Data.Day=DateTime.Today;Save();}
    static readonly Stopwatch watch=new();
    static DateTime? focus,water;
    static bool resting;
    static readonly DispatcherTimer alarms=new(){Interval=TimeSpan.FromSeconds(1)};
    public static void StartReminders()
    {
        if(alarms.IsEnabled)return;
        try{if(Data.WaterMinutes>0)water=DateTime.UtcNow.AddMinutes(Data.WaterMinutes);}
        catch(Exception){return;}
        alarms.Tick+=(_,_)=>{
            if(DateTime.UtcNow>=water)
            {
                water=DateTime.UtcNow.AddMinutes(Data.WaterMinutes);
                SmartToast.Show("نگارخانه","وقت نوشیدن آب است","◉",seconds:10);
            }
            if(DateTime.UtcNow>=focus)
            {
                resting=!resting;
                focus=resting?DateTime.UtcNow.AddMinutes(5):null;
                SmartToast.Show("پومودورو",resting?"پنج دقیقه استراحت":"استراحت تمام شد","◷",seconds:10);
            }
        };
        alarms.Start();
    }

    internal static IEnumerable<Entry> CalendarEntries(string source)
    {
        var lines=Regex.Replace(source,@"\r?\n[ \t]","").Split('\n');
        string? title=null; DateTime? when=null; bool inside=false;
        foreach(var raw in lines)
        {
            var line=raw.TrimEnd('\r');
            if(line=="BEGIN:VEVENT"){inside=true;title=null;when=null;continue;}
            if(!inside)continue;
            if(line=="END:VEVENT")
            {
                if(when!=null && !string.IsNullOrWhiteSpace(title))yield return new(title,when);
                inside=false; continue;
            }
            var split=line.IndexOf(':');
            if(split<0)continue;
            var key=line[..split].Split(';')[0];
            var value=line[(split+1)..];
            if(key=="SUMMARY")title=value.Replace("\\,",",").Replace("\\n"," ").Replace("\\;",";");
            if(key!="DTSTART")continue;
            if(!DateTime.TryParseExact(value.TrimEnd('Z'),new[]{"yyyyMMdd","yyyyMMdd'T'HHmmss","yyyyMMdd'T'HHmm"},
                CultureInfo.InvariantCulture,DateTimeStyles.None,out var time))continue;
            var zone=line[..split].Split(';').FirstOrDefault(s=>s.StartsWith("TZID="));
            if(value.EndsWith('Z'))time=DateTime.SpecifyKind(time,DateTimeKind.Utc).ToLocalTime();
            else if(zone!=null)
            {
                if(!TimeZoneInfo.TryFindSystemTimeZoneById(zone[5..].Trim('"'),out var tz)||tz.IsInvalidTime(time))continue;
                time=TimeZoneInfo.ConvertTime(time,tz,TimeZoneInfo.Local);
            }
            when=time;
        }
    }

    static UIElement Agenda()
    {
        StartReminders();
        var status=Label("",18);
        Live(status,()=>{
            var left=focus-DateTime.UtcNow;
            status.Text=(left.HasValue?(resting?"استراحت ":"تمرکز ")+left.Value.ToString(@"mm\:ss"):"تمرکز ۲۵ دقیقه‌ای")+
                "   ·   کرنومتر "+watch.Elapsed.ToString(@"hh\:mm\:ss")+"   ·   آب "+Glasses+" لیوان";
        });
        var field=Box("کار تازه");
        var date=new DatePicker {SelectedDate=DateTime.Today,Margin=new Thickness(4),MinWidth=155};
        var tasks=new StackPanel();
        void Refresh()
        {
            tasks.Children.Clear();
            foreach(var item in Data.Tasks.Where(x=>date.SelectedDate==null || x.At==null || x.At.Value.Date==date.SelectedDate.Value.Date)
                .OrderBy(x=>x.Done).ThenBy(x=>x.At).ToList())
            {
                var toggle=Btn(item.Done?"بازگردانی":"انجام شد",()=>{
                    var i=Data.Tasks.IndexOf(item);
                    if(i>=0)Data.Tasks[i]=item with{Done=!item.Done};
                    Save();Refresh();
                });
                tasks.Children.Add(Stack(Label((item.Done?"✓ ":"")+(item.At?.ToString("MM/dd HH:mm ")??"")+item.Title),
                    Row(toggle,Btn("حذف",()=>{Data.Tasks.Remove(item);Save();Refresh();}))));
            }
            if(tasks.Children.Count==0)tasks.Children.Add(Label("کاری در این تاریخ ندارید."));
        }
        date.SelectedDateChanged+=(_,_)=>Refresh();
        Refresh();
        var waterButton=Btn(Data.WaterMinutes>0?"توقف یادآور آب":"یادآوری ساعتی آب",()=>{
            Data.WaterMinutes=Data.WaterMinutes==0?60:0;
            water=Data.WaterMinutes>0?DateTime.UtcNow.AddHours(1):null;Save();Page(Agenda);
        });
        return Stack(Card(status,Row(Btn("شروع تمرکز",()=>{focus=DateTime.UtcNow.AddMinutes(25);resting=false;}),
            Btn("لغو",()=>focus=null),Btn("شروع / مکث کرنومتر",()=>{if(watch.IsRunning)watch.Stop();else watch.Start();}),
            Btn("صفر",watch.Reset),Btn("یک لیوان +",Drink),waterButton)),
            Card(Label("کارها و رویدادها",19),field,Row(date,Btn("ثبت کار",()=>{
                if(field.Text.Trim().Length==0)return;
                Data.Tasks.Add(new(field.Text.Trim(),date.SelectedDate));Save();field.Clear();Refresh();
            }),Btn("همه تاریخ‌ها",()=>date.SelectedDate=null),Btn("ورود iCalendar",()=>{
                var open=new Microsoft.Win32.OpenFileDialog{Filter="iCalendar|*.ics;*.ical"};
                if(open.ShowDialog()!=true)return;
                if(new FileInfo(open.FileName).Length>4_000_000)throw new IOException("فایل تقویم بزرگ است");
                var known=Data.Tasks.Select(x=>(x.Title,x.At)).ToHashSet();
                var entries=CalendarEntries(File.ReadAllText(open.FileName)).Where(e=>known.Add((e.Title,e.At))).Take(1000).ToArray();
                Data.Tasks.AddRange(entries);Save();date.SelectedDate=null;Refresh();
                message.Text=entries.Length+" رویداد تازه وارد شد. برای رویداد تکراری فقط نوبت اول وارد می‌شود.";
            })),tasks));
    }
}
