using Microsoft.Win32;
using Shamsa.Services;
using System.Text.Json;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Media;
using System.Windows;

namespace Shamsa.Views;

internal sealed class PhotoRestoreWindow : Window
{
    private static string _cli = RePixel.Installed;
    private readonly string[] _files;
    private readonly ComboBox _mode = ToolUi.Combo(["افزایش وضوح", "ترمیم چهره", "کاهش گردوغبار و خش", "رنگی کردن عکس", "بازسازی جزئیات"]);
    private readonly ComboBox _scale = ToolUi.Combo(["اندازهٔ اصلی", "۲ برابر", "۴ برابر"], 1);
    private readonly ComboBox _strength = ToolUi.Combo(["۲۵٪", "۵۰٪", "۷۵٪", "۱۰۰٪"], 2);
    private readonly TextBlock _hint = ToolUi.Label("", 13, ToolUi.Gold);
    private readonly TextBlock _status = ToolUi.Label("", 13, ToolUi.AccentHi);
    private readonly StackPanel _controls = new();
    private readonly CheckBox fast=ToolUi.Check("سریع · جزئیات ریز ممکن است کمتر شوند",false);
    private readonly Button _stop = ToolUi.Button("توقف");
    private readonly ProgressBar _bar = ToolUi.Progress();
    private CancellationTokenSource? _job;
    private PhotoMode Mode => (PhotoMode)_mode.SelectedIndex;

    public static void Pick()
    {
        var picker = new OpenFileDialog { Multiselect = true, Title = "انتخاب عکس برای احیا",
            Filter = "عکس|*.jpg;*.jpeg;*.png;*.webp;*.tif;*.tiff" };
        if (picker.ShowDialog() == true) Open(picker.FileNames);
    }

    public static void Open(string[] files,int mode=0)
    {
        if (files.Length == 0 || !files.All(RePixel.Supports))
        {
            Notifier.Show("عکس در دسترس نیست یا قالب آن پشتیبانی نمی‌شود.");
            return;
        }
        var w=new PhotoRestoreWindow(files);w._mode.SelectedIndex=mode;w.Show();
    }

    internal PhotoRestoreWindow(string[] files)
    {
        _files = files;
        ToolUi.Style(this);
        Title = "احیای هوشمند عکس  ·  نگارخانه";
        Width = 650; Height = Math.Min(850,SystemParameters.WorkArea.Height*.94); MinWidth = 440; MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var root = new StackPanel { Margin = new Thickness(22) };
        Content = new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var hero=new DockPanel();
        var thumb=new Image{Width=112,Height=96,Stretch=Stretch.Uniform,Margin=new Thickness(0,0,14,0)};
        hero.Children.Add(thumb);
        var head=new StackPanel();
        head.Children.Add(ToolUi.Label("احیای هوشمند",22,ToolUi.Text,FontWeights.Bold));
        head.Children.Add(ToolUi.Label($"{files.Length} عکس · قبل از ذخیره مقایسه کنید. اصل عکس حفظ می‌شود.",13,ToolUi.Muted));
        hero.Children.Add(head);root.Children.Add(hero);
        Loaded+=async(_,_)=>{try{thumb.Source=await Task.Run(()=>PhotoStats.Read(files[0],250));}catch(Exception){_status.Text="پیش‌نمایش این فایل در دسترس نیست.";}};
        root.Children.Add(_controls);
        var settings = new StackPanel();
        settings.Children.Add(ToolUi.Row("نوع پردازش", _mode));
        var scaleRow = ToolUi.Row("اندازهٔ خروجی", _scale);
        var strengthRow = ToolUi.Row("شدت اثر", _strength);
        settings.Children.Add(scaleRow);
        settings.Children.Add(strengthRow);
        settings.Children.Add(fast);settings.Children.Add(_hint);
        _controls.Children.Add(ToolUi.Card(settings));
        void Refresh()
        {
            if (Mode == PhotoMode.Enlarge && _scale.SelectedIndex == 0) _scale.SelectedIndex = 1;
            fast.Visibility=Mode==PhotoMode.Enlarge?Visibility.Visible:Visibility.Collapsed;
            scaleRow.Visibility = Mode is PhotoMode.Dust or PhotoMode.Color ? Visibility.Collapsed : Visibility.Visible;
            strengthRow.Visibility = Mode is PhotoMode.Color or PhotoMode.Faces ? Visibility.Visible : Visibility.Collapsed;
            _hint.Text = Mode switch
            {
                PhotoMode.Faces => "شدت کمتر، ویژگی‌های اصلی چهره را بهتر حفظ می‌کند. بازسازی ممکن است ظاهر فرد را تغییر دهد.",
                PhotoMode.Dust => "ترمیم اسکن در اندازهٔ اصلی ممکن است چند ساعت طول بکشد.",
                PhotoMode.Color => "رنگ‌ها تخمینی‌اند و جای رنگ‌های فعلی عکس را می‌گیرند.",
                PhotoMode.Detail => "مدل مولد ممکن است جزئیات تازه بسازد. برای اسناد حساس مناسب نیست.",
                _ => "برای عکس‌های کوچک، ابتدا خروجی ۲ برابر را امتحان کنید."
            };
            if (Mode is PhotoMode.Color or PhotoMode.Dust or PhotoMode.Detail)
                _hint.Text += " حداقل ۱۶ گیگابایت رم و ۴ گیگابایت حافظهٔ اختصاصی گرافیک لازم است.";
            _status.Text = File.Exists(_cli) ? "مدل‌های مورد نیاز  ·  " + string.Join(" + ", RePixel.Models(Mode))
                : "موتور همراه برنامه پیدا نشد. بستهٔ کامل را دوباره نصب کنید.";
        }
        _scale.SelectionChanged += (_, _) =>
        {
            if (Mode == PhotoMode.Enlarge && _scale.SelectedIndex == 0) _scale.SelectedIndex = 1;
        };
        _mode.SelectionChanged += (_, _) => Refresh();
        Refresh();
        var setup = new WrapPanel { Margin = new Thickness(0, 12, 0, 12) };
        setup.Children.Add(ToolUi.Button("دریافت یا به‌روزرسانی مدل", false, async (_, _) => await StartAsync(true)));
        setup.Children.Add(ToolUi.Button("وضعیت همهٔ مدل‌ها",false,(_,_)=>ModelCenter.Open(this)));
        _controls.Children.Add(setup);
        _controls.Children.Add(ToolUi.Label("برای آزمایش سریع‌تر، افزایش وضوح ۲ برابر را انتخاب کنید. پردازش روی این رایانه انجام می‌شود.", 12, ToolUi.Muted));
        _controls.Children.Add(ToolUi.Button("شروع پردازش", true, async (_, _) => await StartAsync(false)));
        _bar.Margin = new Thickness(0, 14, 0, 8);
        root.Children.Add(_bar);
        root.Children.Add(_status);
        var footer = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
        _stop.IsEnabled = false;
        _stop.Click += (_, _) => _job?.Cancel();
        footer.Children.Add(_stop);
        footer.Children.Add(ToolUi.Button("پوشهٔ عکس اول", false, (_, _) => ShellActions.OpenPath(Path.GetDirectoryName(Path.GetFullPath(files[0]))!)));
        root.Children.Add(footer);
        Closing += (_, e) => { if (_job != null) { e.Cancel = true; _job.Cancel(); } };
    }

    internal static bool ConfirmDownload(Window owner,string model, string terms)
    {
        var dialog = new Window { Owner = owner, Title = "شرایط دریافت مدل  ·  " + model,
            Width = 570, Height = 470, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        ToolUi.Style(dialog);
        var panel = new DockPanel { Margin = new Thickness(18) };
        dialog.Content = panel;
        var buttons = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
        DockPanel.SetDock(buttons, Dock.Bottom);
        buttons.Children.Add(ToolUi.Button("انصراف", false, (_, _) => dialog.DialogResult = false));
        buttons.Children.Add(ToolUi.Button("می‌پذیرم و دانلود می‌کنم", true, (_, _) => dialog.DialogResult = true));
        panel.Children.Add(buttons);
        panel.Children.Add(new ScrollViewer { Content = ToolUi.Label(terms),
            FlowDirection = FlowDirection.LeftToRight, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        return dialog.ShowDialog() == true;
    }

    private async Task StartAsync(bool install)
    {
        string cli = _cli;
        if (!File.Exists(cli)) { _status.Text = "موتور پیدا نشد. بستهٔ کامل نگارخانه را دوباره نصب کنید."; return; }
        using var job = new CancellationTokenSource();
        _job = job;
        _controls.IsEnabled = false;
        _stop.IsEnabled = _bar.IsIndeterminate = true;
        int done = 0;
        try
        {
            using var engine=await ModelTransfer.Verified(cli,job.Token);
            using var status=JsonDocument.Parse(await RePixel.RunAsync(cli,["models","status","--json"],job.Token));
            foreach(var model in RePixel.Models(Mode)){
                var state=ModelCenter.ReadState(status.RootElement,model);
                if(state.Ready)continue;
                var terms=await RePixel.RunAsync(cli,["models","terms",model],job.Token);
                if(string.IsNullOrWhiteSpace(terms)||!ConfirmDownload(this,model,terms))throw new OperationCanceledException();
                await ModelTransfer.Install(cli,model,msg=>_status.Text=msg,job.Token);
            }
            if(install){_status.Text="بررسی مدل‌ها کامل شد. وضعیت سازگاری را در مرکز مدل‌ها ببینید.";return;}
            int[] scales=[1,2,4];
            var timer=new System.Diagnostics.Stopwatch();
            int reviewed=0;
            var queue=new Queue<string>(_files);
            while(queue.Count>0){
                job.Token.ThrowIfCancellationRequested();
                var group=new List<string>();
                int limit=Mode==PhotoMode.Enlarge?4:1;
                while(group.Count<limit&&queue.TryPeek(out var next)&&
                    !group.Any(f=>string.Equals(Path.GetFileNameWithoutExtension(f),Path.GetFileNameWithoutExtension(next),StringComparison.OrdinalIgnoreCase))&&
                    group.Sum(f=>f.Length)+next.Length<30000)group.Add(queue.Dequeue());
                if(group.Count==0)throw new IOException("مسیر عکس بیش از حد طولانی است.");
                var args=RePixel.Arguments(Mode,scales[_scale.SelectedIndex],(_strength.SelectedIndex+1)*25,group[0]);
                var stage=Directory.CreateTempSubdirectory("Shamsa-photo-");
                try{
                    string[] speed=Mode==PhotoMode.Enlarge&&fast.IsChecked==true?["--detail","2"]:[];
                    _status.Text=$"در حال پردازش · {reviewed+1} تا {reviewed+group.Count} از {_files.Length}";
                    timer.Start();
                    await RePixel.RunAsync(cli,[..args[..^1],..speed,"--out",stage.FullName,..group.Select(f=>Path.GetFullPath(f))],job.Token);
                    timer.Stop();
                    foreach(var f in group){
                        job.Token.ThrowIfCancellationRequested();
                        string preview=Path.Combine(stage.FullName,Path.GetFileNameWithoutExtension(f)+"-negarkhaneh.png");
                        if(!File.Exists(preview))throw new IOException("خروجی برای "+Path.GetFileName(f)+" تولید نشد.");
                        if(PhotoPreview.Save(this,f,preview))done++;
                        reviewed++;
                    }
                }finally{try{stage.Delete(true);}catch(IOException){}}
            }
            _status.Text = $"{done} عکس ذخیره شد. کنار اصل عکس · زمان پردازش {timer.Elapsed.TotalSeconds:F1} ثانیه.";
        }
        catch (OperationCanceledException) { _status.Text = $"متوقف شد. تعداد عکس‌های تکمیل‌شده: {done}"; }
        catch (Exception ex) { _status.Text = $"عملیات ناموفق بود. مدل و فضای ذخیره‌سازی را بررسی کنید.\n{_status.Text}\n{ex.Message}"; }
        finally
        {
            _job = null;
            _controls.IsEnabled = true;
            _stop.IsEnabled = _bar.IsIndeterminate = false;
        }
    }
}

internal static class PhotoPreview
{
    internal static bool Save(Window owner,string file,string temp)
    {
        var win=new Window { Title="مقایسهٔ قبل و بعد",Owner=owner,Width=900,Height=670,WindowStartupLocation=WindowStartupLocation.CenterOwner };
        ToolUi.Style(win);
        var root=new DockPanel { Margin=new Thickness(16) };
        win.Content=root;
        var panel=new StackPanel();
        DockPanel.SetDock(panel,Dock.Bottom);
        root.Children.Add(panel);
        var slide=new Slider { Minimum=0, Maximum=1, Value=.5, FlowDirection=FlowDirection.LeftToRight, IsMoveToPointEnabled=true };
        panel.Children.Add(slide);
        panel.Children.Add(ToolUi.Label("سمت راست اصل عکس و سمت چپ نتیجه است. برای مقایسه دستگیره را حرکت دهید."));
        var actions=new WrapPanel();
        panel.Children.Add(actions);
        actions.Children.Add(ToolUi.Button("ذخیرهٔ نسخهٔ جدید",true,(_,_)=>win.DialogResult=true));
        actions.Children.Add(ToolUi.Button("رد این نتیجه",false,(_,_)=>win.DialogResult=false));
        var grid=new Grid { FlowDirection=FlowDirection.LeftToRight,Background=ToolUi.SurfaceHi };
        root.Children.Add(grid);
        var before=new Image { Source=PhotoStats.Read(file,1200) };
        var after=new Image { Source=PhotoStats.Read(temp,1200) };
        grid.Children.Add(before);
        var overlay=new Grid { Background=ToolUi.SurfaceHi };
        overlay.Children.Add(after);
        grid.Children.Add(overlay);
        var line=new Border { Background=ToolUi.Gold,Width=2,HorizontalAlignment=HorizontalAlignment.Left };
        grid.Children.Add(line);
        void Draw()
        {
            double x=grid.ActualWidth*slide.Value;
            overlay.Clip=new RectangleGeometry(new Rect(0,0,x,grid.ActualHeight));
            line.RenderTransform=new TranslateTransform(x,0);
        }
        grid.Cursor=System.Windows.Input.Cursors.SizeWE;
        grid.MouseLeftButtonDown+=(_,e)=>{grid.CaptureMouse();slide.Value=e.GetPosition(grid).X/Math.Max(1,grid.ActualWidth);};
        grid.MouseMove+=(_,e)=>{if(grid.IsMouseCaptured)slide.Value=e.GetPosition(grid).X/Math.Max(1,grid.ActualWidth);};
        grid.MouseLeftButtonUp+=(_,_)=>grid.ReleaseMouseCapture();
        grid.SizeChanged+=(_,_)=>Draw();
        slide.ValueChanged+=(_,_)=>Draw();
        if(win.ShowDialog()!=true)return false;
        string stem=Path.Combine(Path.GetDirectoryName(file)!,Path.GetFileNameWithoutExtension(file)+"-negarkhaneh");
        for(int i=0;;i++)
        {
            string target=stem+(i==0?"":"-"+i)+".png";
            try { File.Copy(temp,target,false); return true; }
            catch(IOException) when(File.Exists(target)) {}
        }
    }

    private static byte[]? Paint(Window owner,BitmapSource src)
    {
        var win=new Window { Title="روی شیء اضافی بکشید",Width=850,Height=680,Owner=owner,WindowStartupLocation=WindowStartupLocation.CenterOwner };
        ToolUi.Style(win);
        var root=new DockPanel { Margin=new Thickness(14) };
        win.Content=root;
        var controls=new WrapPanel { Margin=new Thickness(0,8,0,0) };
        DockPanel.SetDock(controls,Dock.Bottom);
        root.Children.Add(controls);
        double factor=900d/Math.Max(src.PixelWidth,src.PixelHeight);
        var ink=new InkCanvas { Width=src.PixelWidth*factor,Height=src.PixelHeight*factor,Background=new ImageBrush(src){Stretch=Stretch.Fill},FlowDirection=FlowDirection.LeftToRight };
        ink.DefaultDrawingAttributes.Color=Colors.DeepPink;
        var size=new Slider { Minimum=3,Maximum=120,Width=160,Value=30 };
        void SetPen()=>ink.DefaultDrawingAttributes.Width=ink.DefaultDrawingAttributes.Height=size.Value;
        SetPen();
        size.ValueChanged+=(_,_)=>SetPen();
        controls.Children.Add(ToolUi.Label("اندازهٔ قلم"));
        controls.Children.Add(size);
        controls.Children.Add(ToolUi.Button("بازگشت",false,(_,_)=>{if(ink.Strokes.Count>0) ink.Strokes.RemoveAt(ink.Strokes.Count-1);}));
        controls.Children.Add(ToolUi.Button("پاک کردن",false,(_,_)=>ink.Strokes.Clear()));
        controls.Children.Add(ToolUi.Button("حذف شیء",true,(_,_)=>{if(ink.Strokes.Count>0)win.DialogResult=true;}));
        root.Children.Add(new Viewbox { Child=ink,FlowDirection=FlowDirection.LeftToRight });
        if(win.ShowDialog()!=true)return null;
        var drawing=new DrawingVisual();
        using(var dc=drawing.RenderOpen())
        {
            dc.PushTransform(new ScaleTransform(512/ink.Width,512/ink.Height));
            ink.Strokes.Draw(dc);
            dc.Pop();
        }
        var rendered=new RenderTargetBitmap(512,512,96,96,PixelFormats.Pbgra32);
        rendered.Render(drawing);
        byte[] raw=new byte[512*512*4];
        rendered.CopyPixels(raw,512*4,0);
        var mask=new byte[512*512];
        for(int i=0;i<mask.Length;i++)mask[i]=raw[i*4+3];
        return mask;
    }

    internal static async Task<bool> Edit(Window owner,string file,bool erase,CancellationToken token)
    {
        if(!File.Exists(PhotoEngine.Model(erase)))
        {
            string model=erase?"LaMa · ۲۰۸ مگابایت از Hugging Face":"U²-Net کوچک · ۵ مگابایت از سرور مدل";
            if(MessageBox.Show(owner,model+"\nمدل برای پردازش محلی دریافت شود؟","دریافت مدل",MessageBoxButton.YesNo)!=MessageBoxResult.Yes)return false;
            await PhotoEngine.Fetch(erase,token);
        }
        var src=await Task.Run(()=>PhotoStats.Read(file),token);
        token.ThrowIfCancellationRequested();
        byte[]? mask=erase?Paint(owner,src):null;
        if(erase && mask==null)return false;
        string tmp=Path.GetTempFileName();
        try
        {
            await Task.Run(()=>{
                var px=PhotoStats.Pixels(src);
                int w=src.PixelWidth,h=src.PixelHeight;
                PhotoEngine.Edit(px,w,h,mask,token);
                var result=BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,px,w*4);
                var encoder=new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(result));
                using var output=File.Create(tmp);
                encoder.Save(output);
            },token);
            token.ThrowIfCancellationRequested();
            return Save(owner,file,tmp);
        }
        finally { File.Delete(tmp); }
    }
}

internal sealed class PhotoStudio : Window
{
    private readonly ListBox _list=new() { Background=ToolUi.Surface,Foreground=ToolUi.Text,DisplayMemberPath="Title",MinHeight=95 };
    private readonly TextBlock _status=ToolUi.Label("",13,ToolUi.Gold);
    private readonly TextBox _query=ToolUi.Input("",260),_model=ToolUi.Input("qwen3-vl:4b",145);
    private readonly TextBox _caption=ToolUi.Input();
    private readonly Image _photo=new() { Stretch=Stretch.Uniform,FlowDirection=FlowDirection.LeftToRight };
    private readonly TextBlock _count=ToolUi.Label("",13,ToolUi.AccentHi);
    private readonly TextBlock _empty=ToolUi.Label("یک عکس اینجا رها کنید یا از بالا انتخاب کنید",16,ToolUi.Muted);
    private readonly TextBlock _description=ToolUi.Label("",13,ToolUi.Text);
    private readonly Dictionary<string,(long Stamp,long Length,PhotoStats Stats)> cache=new(StringComparer.OrdinalIgnoreCase);
    private int revision;
    private readonly StackPanel _tools=new();
    private readonly Button _stop=ToolUi.Button("توقف");
    private CancellationTokenSource? _job;
    private string[] _files=[];
    private record Row(string File,string Description)
    {
        public string Title=>Path.GetFileName(File)+"    "+Description;
    }
    private string? Selected=>(_list.SelectedItem as Row)?.File;
    internal static void Pick()=>new PhotoStudio([]).Show();
    internal static void Open(string[] files,string tool="")=>new PhotoStudio(files,tool).Show();

    internal PhotoStudio(string[] files,string tool="")
    {
        ToolUi.Style(this);
        Title="استودیوی هوشمند عکس · نگارخانه";
        Width=Math.Min(1170,SystemParameters.WorkArea.Width*.95);Height=Math.Min(850,SystemParameters.WorkArea.Height*.94);MinWidth=640;MinHeight=510;AllowDrop=true;
        WindowStartupLocation=WindowStartupLocation.CenterScreen;
        var root=new DockPanel { Margin=new Thickness(18) };
        Content=root;
        var bottom=new DockPanel();
        DockPanel.SetDock(bottom,Dock.Bottom);
        root.Children.Add(bottom);
        _stop.IsEnabled=false;
        _stop.Click+=(_,_)=>_job?.Cancel();
        bottom.Children.Add(_stop);bottom.Children.Add(_status);
        var toolbar=new ScrollViewer{Content=_tools,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        SizeChanged+=(_,_)=>toolbar.MaxHeight=Math.Max(174,ActualHeight*.44);
        DockPanel.SetDock(toolbar,Dock.Top);root.Children.Add(toolbar);
        bottom.Margin=new Thickness(0,12,0,0);
        _status.MaxHeight=55;_status.ToolTipOpening+=(_,_)=>_status.ToolTip=_status.Text;
        _status.ToolTip="وضعیت";
        Drop+=(_,e)=>{
            if(_job==null&&e.Data.GetData(DataFormats.FileDrop) is string[] paths){
                var pics=paths.Where(RePixel.Supports).ToArray();
                if(pics.Length>0)Set(pics);else _status.Text="عکس JPG، PNG، TIFF یا WebP انتخاب کنید.";
            }
        };
        WrapPanel Line()
        {
            var line=new WrapPanel { Margin=new Thickness(0,4,0,4) };
            _tools.Children.Add(line);
            return line;
        }
        var heading=Line();
        heading.Children.Add(ToolUi.Label("استودیوی عکس   ",23,ToolUi.Text,FontWeights.Bold));
        heading.Children.Add(_count);
        var top=Line();
        top.Children.Add(ToolUi.Button("انتخاب عکس‌ها",true,(_,_)=>{
            var dlg=new Microsoft.Win32.OpenFileDialog { Multiselect=true,Filter="عکس|*.jpg;*.jpeg;*.png;*.tiff;*.tif;*.webp" };
            if(dlg.ShowDialog(this)==true)Set(dlg.FileNames);
        }));
        top.Children.Add(ToolUi.Button("پوشه و زیرپوشه‌ها",false,async (_,_)=>{
            var dlg=new Microsoft.Win32.OpenFolderDialog();
            if(dlg.ShowDialog(this)==true)await Run(async token=>{
                var found=await Task.Run(()=>Directory.EnumerateFiles(dlg.FolderName,"*",new EnumerationOptions {
                    RecurseSubdirectories=true,IgnoreInaccessible=true,AttributesToSkip=FileAttributes.ReparsePoint|FileAttributes.System|FileAttributes.Hidden
                }).Where(f=>{token.ThrowIfCancellationRequested();return RePixel.Supports(f);}).ToArray(),token);
                Set(found);
            });
        }));
        top.Children.Add(ToolUi.Button("همهٔ عکس‌ها",false,(_,_)=>Set(_files)));
        top.Children.Add(ToolUi.Button("میان‌برها",false,(_,_)=>SmartHub.Shortcuts(this)));
        top.Children.Add(ToolUi.Button("مرکز مدل‌ها",false,(_,_)=>ModelCenter.Open(this,_model.Text)));
        var nav=Line();
        var guide=ToolUi.Label("",13,ToolUi.AccentHi);
        _tools.Children.Add(guide);
        var inspect=Line();
        inspect.Children.Add(ToolUi.Button("بررسی کیفیت",false,async (_,_)=>await Analyze(false)));
        inspect.Children.Add(ToolUi.Button("عکس‌های مشابه",false,async (_,_)=>await Analyze(true)));
        var edit=Line();
        edit.Children.Add(ToolUi.Button("احیای عکس",true,(_,_)=>{if(Selected is string f)PhotoRestoreWindow.Open([f]);}));
        edit.Children.Add(ToolUi.Button("احیای گروهی",false,(_,_)=>PhotoRestoreWindow.Open(_list.Items.Cast<Row>().Select(r=>r.File).ToArray())));
        foreach(bool erase in new[]{false,true})
            edit.Children.Add(ToolUi.Button(erase?"حذف شیء":"حذف پس‌زمینه",false,async (_,_)=>{
                if(Selected is string f)await Run(async token=>{
                    _status.Text="در حال آماده‌سازی مدل و تصویر…";
                    _status.Text=await PhotoPreview.Edit(this,f,erase,token)?"نسخهٔ جدید کنار اصل ذخیره شد.":"ذخیره نشد.";
                });
            }));
        edit.Children.Add(ToolUi.Button("نمایش در پوشه",false,(_,_)=>{if(Selected is string f)ShellActions.RevealInExplorer(f);}));
        var help=ToolUi.Label("موضوع جست‌وجو را بنویسید یا یک عکس برای کپشن انتخاب کنید. اگر مدل آماده نباشد راه‌اندازی پیشنهاد می‌شود.",12,ToolUi.Muted);
        _tools.Children.Add(help);
        var vision=Line();
        vision.Children.Add(ToolUi.Label("مدل محلی  "));
        _model.FlowDirection=FlowDirection.LeftToRight;
        vision.Children.Add(_model);
        _query.ToolTip="مثلاً عکس‌های مراسم محرم";
        vision.Children.Add(_query);
        vision.Children.Add(ToolUi.Button("جست‌وجوی معنایی",true,async (_,_)=>await Search()));
        vision.Children.Add(ToolUi.Button("کپشن فارسی",false,async (_,_)=>{
            if(Selected is string f)await Run(async token=>{
                await SmartHub.Prepare(this,_model.Text,token,x=>_status.Text=x);
                _status.Text="در حال نوشتن کپشن…";
                _caption.Text=await LocalVision.Ask(f,_model.Text.Trim(),"",token);
                _status.Text="کپشن را پیش از انتشار بازبینی کنید.";
            });
        }));
        var caption=Line();
        _caption.Width=420;_caption.Height=58;_caption.TextWrapping=TextWrapping.Wrap;_caption.AcceptsReturn=true;_caption.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;
        caption.Children.Add(_caption);
        caption.Children.Add(ToolUi.Button("کپی کپشن",false,(_,_)=>{try{if(_caption.Text.Length>0)Clipboard.SetText(_caption.Text);}catch(System.Runtime.InteropServices.COMException){_status.Text="کپی نشد. دوباره تلاش کنید.";}}));
        var work=new Grid{Margin=new Thickness(0,10,0,0)};
        work.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(34,GridUnitType.Star),MinWidth=205});
        work.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(66,GridUnitType.Star)});
        root.Children.Add(work);
        var library=new DockPanel();
        var libraryTitle=ToolUi.Label("فهرست عکس‌ها",14,ToolUi.Text,FontWeights.Bold);
        DockPanel.SetDock(libraryTitle,Dock.Top);library.Children.Add(libraryTitle);
        _list.BorderThickness=new Thickness(0);
        _list.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty,ScrollBarVisibility.Disabled);
        _list.DisplayMemberPath="";
        _list.ItemTemplate=new DataTemplate(typeof(Row)){
            VisualTree=RowTemplate()
        };
        library.Children.Add(_list);
        work.Children.Add(ToolUi.Card(library));
        var preview=new DockPanel();
        _description.MaxHeight=70;DockPanel.SetDock(_description,Dock.Bottom);preview.Children.Add(_description);
        var stage=new Grid{Background=ToolUi.Bg,ClipToBounds=true};
        _empty.HorizontalAlignment=HorizontalAlignment.Center;_empty.VerticalAlignment=VerticalAlignment.Center;
        stage.Children.Add(_empty);stage.Children.Add(_photo);preview.Children.Add(stage);
        var card=ToolUi.Card(preview,new Thickness(9));card.Margin=new Thickness(8,0,8,0);
        Grid.SetColumn(card,1);work.Children.Add(card);
        _list.SelectionChanged+=async(_,_)=>{
            int id=++revision;
            _caption.Clear();_photo.Source=null;_photo.ToolTip=null;_description.Text="";
            if(_list.SelectedItem is not Row row)return;
            _empty.Text="آماده‌سازی پیش‌نمایش…";
            try{
                await Task.Delay(85);if(id!=revision)return;
                var img=await Task.Run(()=>PhotoStats.Read(row.File,1350));
                if(id!=revision)return;
                _photo.Source=img;_photo.ToolTip=row.File;_empty.Text="";_description.Text=row.Title;
            }catch(Exception){if(id==revision)_empty.Text="عکس خوانده نشد. قالب و دسترسی فایل را بررسی کنید.";}
        };
        Closing+=(_,e)=>{if(_job!=null){e.Cancel=true;_job.Cancel();}};
        Set(files);
        void Page(int index){
            guide.Text=index switch{0=>"کیفیت همهٔ عکس‌ها را بسنجید یا نسخه‌های مشابه را کنار هم ببینید.",1=>"روی عکس انتخابی کار کنید. احیای گروهی فقط فهرست فعلی را پردازش می‌کند.",_=>"برای جست‌وجو یک موضوع بنویسید یا برای عکس انتخابی کپشن بسازید."};
            inspect.Visibility=index==0?Visibility.Visible:Visibility.Collapsed;
            edit.Visibility=index==1?Visibility.Visible:Visibility.Collapsed;
            help.Visibility=vision.Visibility=caption.Visibility=index==2?Visibility.Visible:Visibility.Collapsed;
            for(int i=0;i<nav.Children.Count;i++)((Button)nav.Children[i]).Background=i==index?ToolUi.Accent:ToolUi.SurfaceHi;
        }
        foreach(var (label,index) in new[]{("تحلیل و مقایسه",0),("ویرایش و ترمیم",1),("جست‌وجو و کپشن",2)})
            nav.Children.Add(ToolUi.Button(label,false,(_,_)=>Page(index)));
        Page(Array.IndexOf(SmartHub.Photos,tool) switch { >=6=>2,>=2 or -1=>1,_=>0 });
        if(tool.Length>0)SmartHub.FocusTool(this,_tools,tool);
    }

    private static FrameworkElementFactory RowTemplate(){
        var text=new FrameworkElementFactory(typeof(TextBlock));
        text.SetBinding(TextBlock.TextProperty,new System.Windows.Data.Binding("Title"));
        text.SetValue(TextBlock.TextWrappingProperty,TextWrapping.Wrap);
        text.SetValue(FrameworkElement.MarginProperty,new Thickness(3,8,3,8));
        return text;
    }
    private void Set(string[] files)
    {
        _files=files.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();files=_files;
        ShowRows(files.Select(f=>new Row(f,"")).ToList());
        _status.Text=files.Length==0?"برای شروع، عکس یا پوشه انتخاب کنید.":$"{files.Length} عکس · ابزار ویرایش روی عکس انتخابی اجرا می‌شود.";
    }

    private void ShowRows(List<Row> rows)
    {
        var previous=Selected;
        _list.ItemsSource=rows;
        _count.Text=$"{rows.Count} عکس از {_files.Length}";
        if(rows.Count>0)_list.SelectedIndex=Math.Max(0,rows.FindIndex(x=>x.File==previous));
        else{_photo.Source=null;_empty.Text=_files.Length==0?"عکس را اینجا رها کنید یا از بالا انتخاب کنید":"نتیجه‌ای نیست · «همهٔ عکس‌ها» را بزنید";}

    }

    private async Task Run(Func<CancellationToken,Task> action)
    {
        if(_job!=null)return;
        using var cts=new CancellationTokenSource();
        _job=cts; _stop.IsEnabled=true; _tools.IsEnabled=_list.IsEnabled=false;
        try { await action(cts.Token); }
        catch(Exception) when(cts.IsCancellationRequested){_status.Text="متوقف شد.";}
        catch(System.Net.Http.HttpRequestException e){_status.Text="اتصال را بررسی کنید. برای جست‌وجو یا کپشن Ollama باید اجرا باشد. "+e.Message;}
        catch(Exception e){_status.Text="عملیات انجام نشد. "+e.Message;}
        finally { _tools.IsEnabled=_list.IsEnabled=true; _stop.IsEnabled=false; _job=null; }
    }

    private Task Analyze(bool similar)=>Run(async token=>{
        var stats=new List<PhotoStats>();
        int skipped=0;
        foreach(var f in _files)
        {
            token.ThrowIfCancellationRequested();
            _status.Text=$"تحلیل {stats.Count+skipped+1} از {_files.Length}";
            try {
                var info=new FileInfo(f);
                if(!cache.TryGetValue(f,out var entry)||entry.Stamp!=info.LastWriteTimeUtc.Ticks||entry.Length!=info.Length){
                    entry=(info.LastWriteTimeUtc.Ticks,info.Length,await Task.Run(()=>PhotoStats.Analyze(f),token));
                    if(cache.Count>=5000)cache.Clear();
                    cache[f]=entry;
                }
                stats.Add(entry.Stats);
                if(stats.Count%50==0)await Task.Yield();
            }
            catch(Exception) when(!token.IsCancellationRequested){skipped++;}
        }
        var rows=await Task.Run(()=>{
            var result=new List<Row>();
            if(!similar)return stats.Select(s=>new Row(s.File,s.Advice)).ToList();
            var used=new HashSet<string>();
            int group=0;
            foreach(var best in stats.OrderByDescending(s=>s.Score))
            {
                token.ThrowIfCancellationRequested();
                if(!used.Add(best.File))continue;
                var rest=stats.Where(s=>!used.Contains(s.File)&&best.Similar(s)).ToList();
                if(rest.Count==0)continue;
                result.Add(new(best.File,$"گروه {++group} · پیشنهاد نگهداری · {best.Area:N0} پیکسل"));
                foreach(var s in rest){used.Add(s.File); result.Add(new(s.File,$"گروه {group} · {s.Area:N0} پیکسل"));}
            }
            return result;
        },token);
        ShowRows(rows);
        _status.Text=$"{rows.Count} نتیجهٔ تقریبی · {skipped} عکس خوانده نشد. هیچ فایلی حذف نشده است.";
    });

    private Task Search()=>Run(async token=>{
        if(_files.Length==0){_status.Text="ابتدا عکس انتخاب کنید.";return;}
        string query=_query.Text.Trim();
        if(query.Length==0){_status.Text="موضوعی مانند «مراسم محرم» بنویسید.";return;}
        await SmartHub.Prepare(this,_model.Text,token,x=>_status.Text=x);
        var rows=new List<(int Score,Row Item)>();
        int index=0,skipped=0;
        foreach(var f in _files)
        {
            token.ThrowIfCancellationRequested();
            _status.Text=$"بررسی محتوای عکس {++index} از {_files.Length}";
            try
            {
                using var json=JsonDocument.Parse(await LocalVision.Ask(f,_model.Text.Trim(),query,token));
                int score=json.RootElement.GetProperty("score").GetInt32();
                if(score>=55)rows.Add((score,new(f,$"{score}٪ · "+json.RootElement.GetProperty("reason").GetString())));
            }
            catch(Exception e) when(e is JsonException or KeyNotFoundException or NotSupportedException or FormatException){skipped++;}
        }
        ShowRows(rows.OrderByDescending(r=>r.Score).Select(r=>r.Item).ToList());
        _status.Text=$"{rows.Count} عکس مرتبط · {skipped} مورد قابل ارزیابی نبود.";
    });
}
