using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Shamsa.Desktop.Voice;
using Shamsa.Services;
using Shamsa.Services.Transfer;
using Shamsa.Views;
using Xunit;
using Xunit.Abstractions;

namespace Shamsa.Tests;

[Collection("Hub UI")]
public class EitaaAndSubtitleTests(ITestOutputHelper log)
{
    private static readonly string? Ffmpeg = Environment.GetEnvironmentVariable("NEGAR_FFMPEG") is { Length: > 0 } f && File.Exists(f) ? f : FfmpegManager.GetFfmpegPath();
    private const long Limit = 20L * 1024 * 1024;
    private static Task<(bool Ok, string Error)> Run(params string[] args) => ConverterService.RunFfmpegAsync(Ffmpeg!, [.. new[] { "-nostdin", "-y" }, .. args], null, default);

    /// <summary>Noise that is hard to compress: a big file in a short time.</summary>
    private static async Task MakeAsync(string video, int seconds, string kbps, params string[] codec)
    {
        var r = await Run([.. new[] { "-f", "lavfi", "-i", $"testsrc2=s=1280x720:r=25:d={seconds},noise=alls=40:allf=t", "-f", "lavfi", "-i", $"sine=f=300:d={seconds}", "-pix_fmt", "yuv420p" }, .. codec,
            "-b:v", kbps, "-maxrate", kbps, "-bufsize", kbps, "-g", "50", "-c:a", "aac", video]);
        Assert.True(r.Ok, r.Error);
    }

    // ---------------------------------------------------------------- splitting

    [Fact]
    public void APlanKeepsQualityAndTheNumberOfPartsReasonable()
    {
        MediaStreams Film(int w, int h, double s, string codec = "h264") => new(s, codec, "aac", w, h) { Fps = 30 };
        var ten = VideoSplit.PlanFor(Film(1920, 1080, 600), 900L << 20, 600);
        Assert.False(ten.Copy);
        Assert.InRange(ten.Parts, 3, 10);
        Assert.Equal(2, ten.ResolutionMode);
        var hour = VideoSplit.PlanFor(Film(1920, 1080, 3600), 3000L << 20, 3600);
        Assert.InRange(hour.Parts, 5, 25);
        Assert.True(hour.ResolutionMode is not (1 or 2));
        Assert.Equal(1, VideoSplit.PlanFor(Film(1920, 1080, 40, "hevc"), 60L << 20, 40).ResolutionMode); // room for the full picture
        var small = VideoSplit.PlanFor(Film(1280, 720, 300), 30L << 20, 300);
        Assert.True(small.Copy);
        Assert.Equal(2, small.Parts);
        Assert.False(VideoSplit.PlanFor(Film(1280, 720, 300, "hevc"), 30L << 20, 300).Copy);
    }

    [Theory]
    [InlineData("فیلم بلند.mp4", "6000k", true, "-c:v", "libx264", "-preset", "ultrafast")]
    [InlineData("hevc.mkv", "5000k", false, "-c:v", "libx265", "-preset", "ultrafast", "-x265-params", "log-level=error")]
    public async Task EveryPartFitsAndNothingIsLost(string name, string kbps, bool copied, params string[] codec)
    {
        if (Ffmpeg == null) return;
        string dir = Directory.CreateTempSubdirectory().FullName, video = Path.Combine(dir, name);
        try
        {
            await MakeAsync(video, 40, kbps, codec);
            log.WriteLine($"{name}: {new FileInfo(video).Length:N0}");
            var before = File.GetLastWriteTimeUtc(video);
            var r = await new ConverterService().ConvertFilesAsync(new[] { video }, "split");
            Assert.True(r.Success, r.Message);
            Assert.Contains("قسمت", r.Message);
            string folder = Assert.Single(r.Outputs);
            var parts = Directory.GetFiles(folder).Order(StringComparer.Ordinal).ToList();
            Assert.True(parts.Count >= 2);
            Assert.Equal(Path.GetFileNameWithoutExtension(name) + "_1.mp4", Path.GetFileName(parts[0]));
            double total = 0;
            foreach (var p in parts)
            {
                var s = await FfmpegProbe.ProbeAsync(Ffmpeg, p);
                log.WriteLine($"  {Path.GetFileName(p)}: {new FileInfo(p).Length:N0} {s.DurationSeconds:0.00}s {s.Width}x{s.Height}");
                Assert.InRange(new FileInfo(p).Length, 1000, Limit);
                Assert.True(s is { HasAudio: true, VideoCodec: "h264" });
                total += s.DurationSeconds;
            }
            Assert.InRange(total, 39.7, 40.8);
            Assert.Equal(before, File.GetLastWriteTimeUtc(video));
            if (!copied) Assert.True(parts.Sum(p => new FileInfo(p).Length) > new FileInfo(video).Length * 0.8); // the limit is used for quality
            if (copied) Assert.True(parts.Sum(p => new FileInfo(p).Length) > new FileInfo(video).Length * 0.97); // the same picture data
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task AShortVideoIsNotSplitAndCancellingLeavesNothing()
    {
        if (Ffmpeg == null) return;
        string dir = Directory.CreateTempSubdirectory().FullName, small = Path.Combine(dir, "small.mp4"), big = Path.Combine(dir, "big.mp4");
        try
        {
            await MakeAsync(small, 2, "1000k", "-c:v", "libx264", "-preset", "ultrafast");
            var r = await new ConverterService().ConvertFilesAsync(new[] { small }, "split");
            Assert.False(r.Success);
            Assert.Contains("از قبل زیر ۲۰", r.Message);
            Assert.Empty(Directory.GetDirectories(dir));
            await MakeAsync(big, 30, "9000k", "-c:v", "mpeg4");
            using var stop = new CancellationTokenSource();
            var job = new ConverterService().ConvertFilesAsync(new[] { big }, "split", ct: stop.Token);
            for (int i = 0; i < 100 && Directory.GetDirectories(dir).Length == 0; i++) await Task.Delay(50);
            await Task.Delay(300);
            stop.Cancel();
            Assert.False((await job).Success);
            Assert.Empty(Directory.GetDirectories(dir));
        }
        finally { Directory.Delete(dir, true); }
    }

    // ---------------------------------------------------------------- cover and limit in one step

    [Fact]
    public async Task CoverAndTwentyMegabytesInOneStep()
    {
        if (Ffmpeg == null) return;
        string dir = Directory.CreateTempSubdirectory().FullName, video = Path.Combine(dir, "a.mp4"), picture = Path.Combine(dir, "p.png"), shot = Path.Combine(dir, "first.png"), later = Path.Combine(dir, "later.png");
        try
        {
            await MakeAsync(video, 12, "20000k", "-c:v", "libx264", "-preset", "ultrafast");
            await Run("-f", "lavfi", "-i", "color=c=red:s=900x900", "-frames:v", "1", "-update", "1", picture);
            long source = new FileInfo(video).Length;
            Assert.True(source > 3 << 20);
            const int mb = 3; // small limit: a quick test of the same path
            var r = await VideoCover.ApplyAsync(new CoverRequest(video, 1, picture, true, mb), null, default);
            Assert.True(r.Success, r.Message);
            string output = Assert.Single(r.Outputs);
            log.WriteLine($"{source:N0} -> {new FileInfo(output).Length:N0}");
            Assert.EndsWith("a_eitaa.mp4", output);
            Assert.InRange(new FileInfo(output).Length, mb * 1048576L * 7 / 10, mb * 1048576L);
            Assert.True((await Run("-i", output, "-map", "0:v:0", "-frames:v", "1", "-update", "1", shot)).Ok);
            Assert.True((await Run("-ss", "3", "-i", output, "-map", "0:v:0", "-frames:v", "1", "-update", "1", later)).Ok);
            Assert.True((await Run("-i", output, "-map", "0:v:1", "-f", "null", "-")).Ok);
            Assert.True(Red(shot));
            Assert.False(Red(later));
            var s = await FfmpegProbe.ProbeAsync(Ffmpeg, output);
            Assert.InRange(s.DurationSeconds, 11.9, 12.2);
            Assert.True(s.HasAudio);
        }
        finally { Directory.Delete(dir, true); }
    }

    private static bool Red(string png)
    {
        var bmp = new BitmapImage();
        bmp.BeginInit(); bmp.CacheOption = BitmapCacheOption.OnLoad; bmp.UriSource = new Uri(png); bmp.EndInit();
        var px = new byte[4];
        new FormatConvertedBitmap(bmp, PixelFormats.Bgra32, null, 0).CopyPixels(new Int32Rect(bmp.PixelWidth / 2, bmp.PixelHeight / 2, 1, 1), px, 4, 0);
        return px[2] > 180 && px[1] < 70 && px[0] < 70;
    }

    // ---------------------------------------------------------------- received files by kind

    [Fact]
    public void LooseFilesGoToTheirOwnFolders()
    {
        string At(string name) => SmartOrganizerService.CategoryFolders[FileKinds.FromExtension(Path.GetExtension(name))];
        Assert.Equal(("Images", "Videos", "Audio", "Documents", "Others"), (At("a.heic"), At("b.MP4"), At("c.m4a"), At("d.pdf"), At("e.xyz")));
        Assert.Equal("Others", At("بدون پسوند"));
        Assert.True(new TransferSettings().SortByKind);
    }

    // ---------------------------------------------------------------- subtitles

    [Fact]
    public void WordsBecomeReadableLines()
    {
        var words = new List<SpokenWord>();
        double t = 0;
        void Say(string text, double pause) { foreach (var w in text.Split(' ')) { words.Add(new SpokenWord(w, t, t + 0.3, 0.9)); t += 0.35; } t += pause; }
        Say("سلام به همهٔ دوستان", 1);
        Say("امروز می‌خواهیم دربارهٔ یک موضوع خیلی مهم و جالب با هم صحبت کنیم و بعد از آن به پرسش‌های شما جواب بدهیم", 1);
        words.Insert(2, new SpokenWord("[unk]", 0.7, 0.71, 0.1));
        var cues = AutoSubtitle.BuildCues(words);
        Assert.Equal("سلام به همهٔ دوستان", cues[0].Text);
        Assert.True(cues.Count >= 3);
        Assert.All(cues, c => { Assert.True(c.Text.Length <= 62); Assert.True(c.End - c.Start is >= 0.85 and <= 6.2); });
        for (int i = 1; i < cues.Count; i++) Assert.True(cues[i].Start >= cues[i - 1].End);
        Assert.Equal(words.Count - 1, cues.Sum(c => c.Text.Split(' ').Length));
        Assert.Empty(AutoSubtitle.BuildCues([]));
    }

    [Fact]
    public void TheSrtIsValid()
    {
        string srt = AutoSubtitle.ToSrt([new SubtitleCue { Start = 0, End = 1.2345, Text = "سلام\n\nدنیا" }, new SubtitleCue { Start = 2, End = 3, Text = "  " }, new SubtitleCue { Start = 3661.5, End = 3663, Text = "پایان" }]);
        Assert.Equal("1\r\n00:00:00,000 --> 00:00:01,234\r\nسلام\r\nدنیا\r\n\r\n2\r\n01:01:01,500 --> 01:01:03,000\r\nپایان\r\n\r\n", srt);
    }

    /// <summary>The recording that comes with the Persian speech package, put into a video, heard, and written onto it.</summary>
    [Fact]
    public async Task PersianSpeechIsHeardAndWrittenOnTheFilm()
    {
        string speech = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Shamsa", "speech"), wav = Path.Combine(speech, "vosk-model-small-fa-0.42", "test", "test.wav");
        if (Ffmpeg == null || !File.Exists(wav)) { log.WriteLine("Persian speech package is not installed: not measured"); return; }
        string dir = Directory.CreateTempSubdirectory().FullName, video = Path.Combine(dir, "گفتگو.mp4"), pcm = Path.Combine(dir, "s.pcm"), before = VoiceEngine.Parent;
        try
        {
            VoiceEngine.Parent = speech;
            Assert.True((await Run("-f", "lavfi", "-i", "color=c=blue:s=640x360:r=25", "-i", wav, "-shortest", "-pix_fmt", "yuv420p", "-c:a", "aac", video)).Ok);
            Assert.True((await AutoSubtitle.ExtractAsync(Ffmpeg, video, pcm, null, default, 0)).Ok);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            List<SpokenWord> words;
            using (var s = File.OpenRead(pcm)) words = await Task.Run(() => AutoSubtitle.Listen(s, null, default));
            var cues = AutoSubtitle.BuildCues(words);
            log.WriteLine($"{new FileInfo(pcm).Length / 32000.0:0.0}s of sound in {clock.Elapsed.TotalSeconds:0.0}s; expected: {File.ReadAllText(Path.Combine(speech, "vosk-model-small-fa-0.42", "test", "test.txt"))}");
            foreach (var c in cues) log.WriteLine($"{c.Start:0.00}-{c.End:0.00} ({c.Confidence:0.00}) {c.Text}");
            Assert.NotEmpty(cues);
            string srt = Path.Combine(dir, "گفتگو.srt");
            File.WriteAllText(srt, AutoSubtitle.ToSrt(cues), new System.Text.UTF8Encoding(true));
            foreach (var action in new[] { "subburn:std", "subsoft" })
            {
                var r = await new ConverterService().ConvertFilesAsync(new[] { video, srt }, action);
                Assert.True(r.Success, r.Message);
            }
            using var stop = new CancellationTokenSource();
            stop.Cancel();
            Assert.Throws<OperationCanceledException>(() => { using var s = File.OpenRead(pcm); AutoSubtitle.Listen(s, null, stop.Token); });
        }
        finally { VoiceEngine.Parent = before; Directory.Delete(dir, true); }
    }

    [Fact]
    public void TheNewToolsAreOffered()
    {
        string dir = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string a = Path.Combine(dir, "a.mp4"), b = Path.Combine(dir, "b.mp4"), c = Path.Combine(dir, "c.jpg");
            foreach (var f in new[] { a, b, c }) File.WriteAllText(f, "x");
            var share = DonutMenuCatalog.Submenu("share", new[] { a })!.Items.Select(i => i.Action).ToList();
            Assert.Contains("split", share);
            Assert.Contains("cover", share);
            Assert.InRange(share.Count, 6, DonutMenuCatalog.MaxSlices);
            Assert.DoesNotContain("split", DonutMenuCatalog.Submenu("share", new[] { c })!.Items.Select(i => i.Action));
            Assert.Contains(DonutMenuCatalog.Primary(new[] { a }).Items, i => i.Submenu == "subtitle");
            Assert.Equal("autosub", Assert.Single(DonutMenuCatalog.Submenu("subtitle", new[] { a })!.Items).Action);
            Assert.DoesNotContain(DonutMenuCatalog.Primary(new[] { a, b }).Items, i => i.Submenu == "subtitle");
            foreach (var action in new[] { "split", "autosub" })
            {
                Assert.True(MediaActions.IsKnownAction(action));
                Assert.Contains(ExplorerMenu.EntriesFor(".mp4"), e => e.Arguments.Contains("--action " + action + " "));
            }
            Assert.InRange(ExplorerMenu.EntriesFor(".mp4").Count, 1, 16); // Windows shows no more
        }
        finally { Directory.Delete(dir, true); }
    }

    /// <summary>Picture of the subtitle window (NEGAR_RENDER_DIR=folder).</summary>
    [Fact]
    public void RenderSubtitleWindow()
    {
        if (Environment.GetEnvironmentVariable("NEGAR_RENDER_DIR") is not { Length: > 0 } output || Ffmpeg == null) return;
        DesktopThemeAndClockTests.RunSta(() =>
        {
            string dir = Directory.CreateTempSubdirectory().FullName, video = Path.Combine(dir, "گفتگو.mp4");
            var application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            try
            {
                application.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/Shamsa;component/Themes/Dark.xaml", UriKind.Relative) });
                System.Threading.SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext());
                Task.Run(() => Run("-f", "lavfi", "-i", "mandelbrot=s=1280x720:r=25", "-t", "8", "-pix_fmt", "yuv420p", "-preset", "ultrafast", video)).GetAwaiter().GetResult();
                void Wait(double seconds)
                {
                    var frame = new System.Windows.Threading.DispatcherFrame();
                    var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(seconds) };
                    timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
                    timer.Start();
                    System.Windows.Threading.Dispatcher.PushFrame(frame);
                }
                var w = new AutoSubtitleWindow(video);
                var content = UiHost.TakeContent(w)!;
                System.Windows.Documents.TextElement.SetFontFamily(content, (FontFamily)application.FindResource("UiFont"));
                var host = new System.Windows.Controls.Grid { Background = ToolUi.Bg, Children = { content } };
                _ = w.InitializeAsync(startNow: false);
                w.ShowCues([
                    new() { Start = 0.4, End = 2.8, Text = "سلام به همهٔ دوستان عزیز", Confidence = 0.96 },
                    new() { Start = 3.2, End = 6.1, Text = "امروز دربارهٔ نگارخانه صحبت می‌کنیم", Confidence = 0.91 },
                    new() { Start = 6.5, End = 7.6, Text = "و این خط باید بازبینی شود", Confidence = 0.52 }]);
                host.Measure(new Size(804, 760)); host.Arrange(new Rect(0, 0, 804, 760)); host.UpdateLayout();
                Wait(4);
                host.Measure(new Size(804, 760)); host.Arrange(new Rect(0, 0, 804, 760)); host.UpdateLayout();
                var bitmap = new RenderTargetBitmap(804, 760, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(host);
                var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bitmap));
                using (var fs = File.Create(Path.Combine(output, "subtitle.png"))) png.Save(fs);
                string? srt = w.Save();
                Assert.EndsWith("گفتگو.srt", srt);
                Assert.Contains("نگارخانه", File.ReadAllText(srt!));
                w.Close();
            }
            finally { application.Shutdown(); Directory.Delete(dir, true); }
        });
    }
}
