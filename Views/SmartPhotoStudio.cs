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

    private PhotoRestoreWindow(string[] files)
    {
        _files = files;
        ToolUi.Style(this);
        Title = "احیای هوشمند عکس  ·  نگارخانه";
        Width = 580; Height = 670; MinWidth = 440; MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var root = new StackPanel { Margin = new Thickness(22) };
        Content = new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        root.Children.Add(ToolUi.Label("احیای هوشمند عکس", 22, ToolUi.Text, FontWeights.Bold));
        root.Children.Add(ToolUi.Label($"{files.Length} عکس  ·  خروجی PNG کنار هر عکس با پسوند ‎-negarkhaneh‎ ذخیره می‌شود. اصل عکس محفوظ می‌ماند.", 13, ToolUi.Muted));
        root.Children.Add(_controls);
        var settings = new StackPanel();
        settings.Children.Add(ToolUi.Row("نوع پردازش", _mode));
        var scaleRow = ToolUi.Row("اندازهٔ خروجی", _scale);
        var strengthRow = ToolUi.Row("شدت اثر", _strength);
        settings.Children.Add(scaleRow);
        settings.Children.Add(strengthRow);
        settings.Children.Add(_hint);
        _controls.Children.Add(ToolUi.Card(settings));
        void Refresh()
        {
            if (Mode == PhotoMode.Enlarge && _scale.SelectedIndex == 0) _scale.SelectedIndex = 1;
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
        _controls.Children.Add(setup);
        _controls.Children.Add(ToolUi.Label("اگر مدل را قبلاً در RePixel دریافت کرده‌اید، مستقیماً پردازش را شروع کنید. عکس‌ها روی همین رایانه پردازش می‌شوند.", 12, ToolUi.Muted));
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

    private bool ConfirmDownload(string model, string terms)
    {
        var dialog = new Window { Owner = this, Title = "شرایط دریافت مدل  ·  " + model,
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
            using var engine=File.OpenRead(cli);
            if(Convert.ToHexStringLower(await System.Security.Cryptography.SHA256.HashDataAsync(engine,job.Token))!="692c9e473fe6ff9f37a43dec84199789a5b887a0081b2f60700f1a537027ff32")
                throw new IOException("موتور با نسخهٔ رسمی همراه برنامه مطابقت ندارد. برنامه را از بخش به‌روزرسانی ترمیم کنید.");
            if (install)
            {
                foreach (var model in RePixel.Models(Mode))
                {
                    _status.Text = $"بررسی شرایط مدل {model}…";
                    string terms = await RePixel.RunAsync(cli, ["models", "terms", model], job.Token);
                    if (string.IsNullOrWhiteSpace(terms)) throw new IOException("شرایط مدل دریافت نشد.");
                    if (!ConfirmDownload(model, terms))
                    { _status.Text = "دریافت مدل متوقف شد."; return; }
                    _status.Text = $"در حال دریافت {model}…";
                    await RePixel.RunAsync(cli, ["models", "download", model, "--accept-terms"], job.Token);
                }
                _status.Text = "مدل‌ها آماده‌اند. می‌توانید پردازش را شروع کنید.";
                return;
            }
            int[] scales = [1, 2, 4];
            int reviewed=0;
            foreach (string file in _files)
            {
                _status.Text = $"عکس {++reviewed} از {_files.Length}  ·  {Path.GetFileName(file)}";
                var args = RePixel.Arguments(Mode, scales[_scale.SelectedIndex], (_strength.SelectedIndex + 1) * 25, file);
                var staging=Directory.CreateTempSubdirectory("Shamsa-photo-");
                try
                {
                    try{await RePixel.RunAsync(cli, [.. args, "--out", staging.FullName], job.Token);}
                    catch(IOException e) when(e.Message.Contains("model",StringComparison.OrdinalIgnoreCase)){
                        if(MessageBox.Show(this,"مدل آماده نیست. شرایط دریافت و به‌روزرسانی را بررسی می‌کنید؟","مدل ترمیم",MessageBoxButton.YesNo)!=MessageBoxResult.Yes)throw;
                        foreach(var m in RePixel.Models(Mode)){
                            var terms=await RePixel.RunAsync(cli,["models","terms",m],job.Token);
                            if(string.IsNullOrWhiteSpace(terms)||!ConfirmDownload(m,terms))throw new OperationCanceledException();
                            _status.Text="دریافت "+m;
                            await RePixel.RunAsync(cli,["models","download",m,"--accept-terms"],job.Token);
                        }
                        await RePixel.RunAsync(cli,[..args,"--out",staging.FullName],job.Token);
                    }
                    job.Token.ThrowIfCancellationRequested();
                    string preview=Directory.EnumerateFiles(staging.FullName,"*.png").Single();
                    if(PhotoPreview.Save(this,file,preview))done++;
                }
                finally { staging.Delete(true); }
            }
            _status.Text = $"{done} عکس ذخیره شد. خروجی‌ها کنار عکس‌های اصلی هستند.";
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
    private readonly Image _photo=new() { Height=205,Stretch=Stretch.Uniform };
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

    private PhotoStudio(string[] files,string tool="")
    {
        ToolUi.Style(this);
        Title="استودیوی هوشمند عکس · نگارخانه";
        Width=950;Height=830;MinWidth=650;MinHeight=560;
        WindowStartupLocation=WindowStartupLocation.CenterScreen;
        var root=new DockPanel { Margin=new Thickness(18) };
        Content=root;
        var bottom=new DockPanel();
        DockPanel.SetDock(bottom,Dock.Bottom);
        root.Children.Add(bottom);
        _stop.IsEnabled=false;
        _stop.Click+=(_,_)=>_job?.Cancel();
        bottom.Children.Add(_stop);bottom.Children.Add(_status);
        DockPanel.SetDock(_tools,Dock.Top);
        root.Children.Add(_tools);
        WrapPanel Line()
        {
            var line=new WrapPanel { Margin=new Thickness(0,4,0,4) };
            _tools.Children.Add(line);
            return line;
        }
        _tools.Children.Add(ToolUi.Label("استودیوی عکس",22,ToolUi.Gold,FontWeights.Bold));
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
        top.Children.Add(ToolUi.Button("مدل‌ها",false,(_,_)=>SmartHub.Launch("مدیریت مدل‌ها",[])));
        var nav=Line();
        var inspect=Line();
        inspect.Children.Add(ToolUi.Button("بررسی کیفیت",false,async (_,_)=>await Analyze(false)));
        inspect.Children.Add(ToolUi.Button("عکس‌های مشابه",false,async (_,_)=>await Analyze(true)));
        var edit=Line();
        edit.Children.Add(ToolUi.Button("احیای عکس",true,(_,_)=>{if(Selected is string f)PhotoRestoreWindow.Open([f]);}));
        edit.Children.Add(ToolUi.Button("احیای گروهی",false,(_,_)=>PhotoRestoreWindow.Open(_files)));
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
        _caption.Width=550;_caption.Height=58;_caption.TextWrapping=TextWrapping.Wrap;_caption.AcceptsReturn=true;_caption.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;
        caption.Children.Add(_caption);
        caption.Children.Add(ToolUi.Button("کپی کپشن",false,(_,_)=>{if(_caption.Text.Length>0)Clipboard.SetText(_caption.Text);}));
        DockPanel.SetDock(_photo,Dock.Top);
        root.Children.Add(_photo);
        root.Children.Add(_list);
        _list.SelectionChanged+=(_,_)=>{
            _caption.Clear(); _photo.Source=null;
            if(Selected is not string path)return;
            try { _photo.Source=PhotoStats.Read(path,480);_photo.ToolTip=path; }
            catch(Exception e){_status.Text=e.Message;}
        };
        Closing+=(_,e)=>{if(_job!=null){e.Cancel=true;_job.Cancel();}};
        Set(files);
        void Page(int index){
            inspect.Visibility=index==0?Visibility.Visible:Visibility.Collapsed;
            edit.Visibility=index==1?Visibility.Visible:Visibility.Collapsed;
            help.Visibility=vision.Visibility=caption.Visibility=index==2?Visibility.Visible:Visibility.Collapsed;
            for(int i=0;i<nav.Children.Count;i++)((Button)nav.Children[i]).Background=i==index?ToolUi.Accent:ToolUi.SurfaceHi;
        }
        foreach(var (label,index) in new[]{("تحلیل و مقایسه",0),("ویرایش و ترمیم",1),("جست‌وجو و کپشن",2)})
            nav.Children.Add(ToolUi.Button(label,false,(_,_)=>Page(index)));
        Page(Array.IndexOf(SmartHub.Photos,tool) switch { >=6=>2,>=2=>1,_=>0 });
        if(tool.Length>0)SmartHub.FocusTool(this,_tools,tool);
    }

    private void Set(string[] files)
    {
        _files=files;
        ShowRows(files.Select(f=>new Row(f,"")).ToList());
        _status.Text=files.Length==0?"برای شروع، عکس یا پوشه انتخاب کنید.":$"{files.Length} عکس · ابزار ویرایش روی عکس انتخابی اجرا می‌شود.";
    }

    private void ShowRows(List<Row> rows)
    {
        _list.ItemsSource=rows;
        if(rows.Count>0)_list.SelectedIndex=0;
    }

    private async Task Run(Func<CancellationToken,Task> action)
    {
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
            try { stats.Add(await Task.Run(()=>PhotoStats.Analyze(f),token)); }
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
