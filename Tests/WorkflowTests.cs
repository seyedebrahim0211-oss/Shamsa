using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Shamsa.Desktop.Voice;
using Shamsa.Services;
using Shamsa.Views;
using Xunit;
using Xunit.Abstractions;

namespace Shamsa.Tests;

[Collection("Hub UI")]
public class WorkflowTests(ITestOutputHelper log)
{
    private static readonly string? Ffmpeg = Environment.GetEnvironmentVariable("NEGAR_FFMPEG") is { Length: > 0 } f && File.Exists(f) ? f : FfmpegManager.GetFfmpegPath();
    private static Task<(bool Ok, string Error)> Run(params string[] args) => ConverterService.RunFfmpegAsync(Ffmpeg!, [.. new[] { "-nostdin", "-y" }, .. args], null, default);

    private static async Task Film(string path, int seconds = 4, string size = "1280x720", bool sound = true, params string[] codec)
    {
        List<string> a = ["-f", "lavfi", "-i", $"testsrc2=s={size}:r=25:d={seconds}"];
        if (sound) a.AddRange(["-f", "lavfi", "-i", $"sine=f=300:d={seconds}"]);
        a.AddRange(["-pix_fmt", "yuv420p", .. codec.Length > 0 ? codec : ["-c:v", "libx264", "-preset", "ultrafast", "-c:a", "aac"], path]);
        var r = await Run([.. a]);
        Assert.True(r.Ok, r.Error);
    }

    private static async Task With(MediaWorkflow[] flows, Func<string, Task> test)
    {
        string dir = Directory.CreateTempSubdirectory().FullName;
        var before = SettingsService.Current.Workflows;
        try { MediaWorkflows.Save(flows); await test(dir); }
        finally { SettingsService.Current.Workflows = before; Directory.Delete(dir, true); }
    }

    private static async Task<Color> Pixel(string video, string at, string png)
    {
        Assert.True((await Run("-ss", at, "-i", video, "-map", "0:V:0", "-frames:v", "1", "-update", "1", png)).Ok);
        var bmp = new BitmapImage();
        bmp.BeginInit(); bmp.CacheOption = BitmapCacheOption.OnLoad; bmp.CreateOptions = BitmapCreateOptions.IgnoreImageCache; bmp.UriSource = new Uri(png); bmp.EndInit();
        var px = new byte[4];
        new FormatConvertedBitmap(bmp, PixelFormats.Bgra32, null, 0).CopyPixels(new Int32Rect(bmp.PixelWidth / 2, bmp.PixelHeight / 2, 1, 1), px, 4, 0);
        return Color.FromRgb(px[2], px[1], px[0]);
    }

    private static bool Red(Color c) => c is { R: > 180, G: < 70, B: < 70 };

    [Fact]
    public void StepsAlwaysRunInTheOrderThatWorks()
    {
        var all = new MediaWorkflow { Crop = "916", Subtitle = 1, SubtitleStyle = "box", Speed = "2", Watermark = true, Mute = true, CleanSound = true, StripInfo = true, Cover = 1, Size = "eitaa" };
        Assert.Equal(["listen", "crop:916", "picture", "subburn:box", "speed:2", "watermark", "mute", "frame", "compress:eitaa", "cover"], all.StepsFor("a.mp4"));
        Assert.Equal(["crop:916", "watermark", "strip", "compress:eitaa"], all.StepsFor("a.jpg"));
        Assert.Equal(["silence", "normalize", "speed:2", "compress:eitaa"], all.StepsFor("a.mp3"));
        Assert.Empty(all.StepsFor("a.docx"));
        var split = new MediaWorkflow { Cover = 1, Size = "split" };
        Assert.Equal(["picture", "frame", "split"], split.StepsFor("a.mkv"));
        Assert.Empty(split.StepsFor("a.png"));
        Assert.Equal(["compress:eitaa"], new MediaWorkflow { Crop = "11", Size = "eitaa" }.StepsFor("a.gif"));
        Assert.NotNull(MediaWorkflows.Problem(new MediaWorkflow()));
        Assert.NotNull(MediaWorkflows.Problem(new MediaWorkflow { Cover = 3, CoverImage = @"Z:\none.png" }));
        Assert.All(MediaWorkflows.Defaults(), w => Assert.NotEmpty(w.StepsFor("a.mp4")));
        Assert.Null(MediaWorkflows.Problem(MediaWorkflows.Defaults()[0])); // works without setting anything up
    }

    [Fact]
    public void DamagedSettingsBecomeUsable()
    {
        var list = MediaWorkflows.Clean([new() { Id = "AB-c:1", Name = " ", Crop = "7", Speed = "9", Size = "rm", Subtitle = 8, Cover = -1, CoverSecond = double.NaN }, new() { Id = "abc1" }, null!, new() { Id = null!, Icon = null!, WatchFolder = null!, CoverImage = null!, Size = null! }]);
        Assert.Equal(3, list.Count);
        Assert.Equal("abc1", list[0].Id);
        Assert.Equal(3, list.Select(w => w.Id).Distinct().Count());
        Assert.Equal(("", "", "", 2, 0, 0d), (list[0].Crop, list[0].Speed, list[0].Size, list[0].Subtitle, list[0].Cover, list[0].CoverSecond));
        Assert.All(list, w => Assert.False(string.IsNullOrWhiteSpace(w.Name) || string.IsNullOrWhiteSpace(w.Icon)));
        string json = System.Text.Json.JsonSerializer.Serialize(new CompressionSettings { Intermediate = true, SourceBytes = 5, ReserveBytes = 6, EncodeAudio = true });
        foreach (var never in new[] { "Intermediate", "SourceBytes", "ReserveBytes", "EncodeAudio" }) Assert.DoesNotContain(never, json);
    }

    [Fact]
    public async Task EverythingAtOnceGivesOneGoodFile()
    {
        if (Ffmpeg == null) return;
        string text = SettingsService.Current.WatermarkText;
        SettingsService.Current.WatermarkText = "نگارخانه";
        try
        {
            await With([new() { Id = "all", Name = "همه", Crop = "916", Subtitle = 1, SubtitleStyle = "box", Speed = "2", Watermark = true, Cover = 3, Size = "eitaa" }], async dir =>
            {
                string video = Path.Combine(dir, "فیلم من.mkv"), picture = Path.Combine(dir, "p.png");
                await Film(video, 6);
                Assert.True((await Run("-f", "lavfi", "-i", "color=c=red:s=600x900", "-frames:v", "1", "-update", "1", picture)).Ok);
                var flow = MediaWorkflows.Find("all")!; flow.CoverImage = picture; MediaWorkflows.Save([flow]);
                File.WriteAllText(Path.Combine(dir, "فیلم من.srt"), "1\r\n00:00:00,000 --> 00:00:05,000\r\nسلام\r\n");
                byte[] before = File.ReadAllBytes(video);
                var seen = new List<double>();
                var r = await new ConverterService().ConvertFilesAsync(new[] { video }, "flow:all", new Direct(p => seen.Add(p.Overall)));
                log.WriteLine(r.Message);
                Assert.True(r.Success, r.Message);
                string output = Assert.Single(r.Outputs);
                Assert.Equal("فیلم من_ready.mp4", Path.GetFileName(output));
                Assert.Equal(before, File.ReadAllBytes(video));
                Assert.Equal(4, Directory.GetFiles(dir).Length); // film, subtitle, picture, result
                var s = await FfmpegProbe.ProbeAsync(Ffmpeg, output);
                log.WriteLine(s.ToString());
                Assert.InRange(s.DurationSeconds, 2.8, 3.3);
                Assert.True(s is { HasAudio: true, VideoCodec: "h264", AudioCodec: "aac" });
                Assert.InRange(s.Width / (double)s.Height, 0.55, 0.57);
                Assert.True((await Run("-i", output, "-map", "0:v:1", "-frames:v", "1", "-f", "null", "-")).Ok); // attached cover
                Assert.True(Red(await Pixel(output, "0", Path.Combine(dir, "a.png"))));
                Assert.False(Red(await Pixel(output, "1.5", Path.Combine(dir, "b.png"))));
                Assert.Equal(seen.Order(), seen); // progress never goes back
                Assert.Equal(1, seen[^1], 2);
            });
        }
        finally { SettingsService.Current.WatermarkText = text; }
    }

    private sealed class Direct(Action<ConversionProgress> on) : IProgress<ConversionProgress> { public void Report(ConversionProgress p) => on(p); }

    [Theory]
    [InlineData("a.avi", true, "-c:v", "mpeg4", "-c:a", "pcm_s16le")]
    [InlineData("b.webm", true, "-c:v", "libvpx-vp9", "-deadline", "realtime", "-cpu-used", "8", "-c:a", "libvorbis")]
    [InlineData("c.mov", false, "-c:v", "libx264", "-preset", "ultrafast")]
    [InlineData("d.wmv", true, "-c:v", "wmv2", "-c:a", "wmav2")]
    public async Task UnusualFilesWorkWithoutCompression(string name, bool sound, params string[] codec)
    {
        if (Ffmpeg == null) return;
        await With([new() { Id = "x", Crop = "11", Cover = 1 }, new() { Id = "m", Mute = true }, new() { Id = "s", Speed = "1.5", Cover = 2, CoverFirstFrame = false }], async dir =>
        {
            string video = Path.Combine(dir, name);
            await Film(video, 3, "640x360", sound, codec);
            foreach (var id in new[] { "x", "m", "s" })
            {
                var r = await new ConverterService().ConvertFilesAsync(new[] { video }, "flow:" + id);
                log.WriteLine($"{id}: {r.Message}");
                Assert.True(r.Success, r.Message);
                var s = await FfmpegProbe.ProbeAsync(Ffmpeg, Assert.Single(r.Outputs));
                Assert.Equal(id != "m" && sound, s.HasAudio);
                Assert.Equal(id == "x" ? 360 : 640, s.Width);
                Assert.InRange(s.DurationSeconds, id == "s" ? 1.8 : 2.8, id == "s" ? 2.3 : 3.3);
            }
        });
    }

    [Fact]
    public async Task ALimitHoldsForAFileThatWasSmallBefore()
    {
        if (Ffmpeg == null) return;
        await With([new() { Id = "e", Watermark = true, Cover = 1, Size = "mb10" }], async dir =>
        {
            string text = SettingsService.Current.WatermarkText;
            SettingsService.Current.WatermarkText = "نگارخانه";
            try
            {
                // Economical HEVC just below 10 MB; as H.264 of the same quality it would be larger.
                string video = Path.Combine(dir, "a.mp4");
                Assert.True((await Run("-f", "lavfi", "-i", "testsrc2=s=1280x720:r=25:d=12,noise=alls=30:allf=t", "-pix_fmt", "yuv420p", "-c:v", "libx265", "-preset", "ultrafast", "-b:v", "5500k", "-x265-params", "log-level=error", video)).Ok);
                log.WriteLine($"{new FileInfo(video).Length:N0}");
                Assert.InRange(new FileInfo(video).Length, 7L << 20, 10L << 20);
                var r = await new ConverterService().ConvertFilesAsync(new[] { video }, "flow:e");
                Assert.True(r.Success, r.Message);
                log.WriteLine($"{new FileInfo(r.Outputs[0]).Length:N0} {r.Message}");
                Assert.InRange(new FileInfo(r.Outputs[0]).Length, 1L << 20, 10L << 20);
            }
            finally { SettingsService.Current.WatermarkText = text; }
        });
    }

    [Fact]
    public async Task PicturesSoundsAndFailures()
    {
        if (Ffmpeg == null) return;
        await With([new() { Id = "p", Name = "انتشار", Crop = "11", StripInfo = true, CleanSound = true, Size = "wa" }], async dir =>
        {
            string photo = Path.Combine(dir, "a.jpg"), voice = Path.Combine(dir, "b.wav"), broken = Path.Combine(dir, "c.mp4"), doc = Path.Combine(dir, "d.txt");
            Assert.True((await Run("-f", "lavfi", "-i", "testsrc2=s=1600x900", "-frames:v", "1", "-update", "1", photo)).Ok);
            Assert.True((await Run("-f", "lavfi", "-i", "sine=f=300:d=3", "-af", "adelay=1500:all=1,apad=pad_dur=1.5", voice)).Ok);
            File.WriteAllText(broken, "not a film"); File.WriteAllText(doc, "x");
            var r = await new ConverterService().ConvertFilesAsync(new[] { photo, voice, broken, doc }, "flow:p");
            log.WriteLine(r.Message);
            Assert.True(r.Success);
            Assert.Equal(["a_ready.jpg", "b_ready.mp3"], r.Outputs.Select(Path.GetFileName));
            Assert.Equal([broken], r.Failed!);
            using (var s = File.OpenRead(r.Outputs[0])) { var f = BitmapFrame.Create(s, BitmapCreateOptions.None, BitmapCacheOption.OnLoad); Assert.Equal((900, 900), (f.PixelWidth, f.PixelHeight)); }
            Assert.InRange((await FfmpegProbe.ProbeAsync(Ffmpeg, r.Outputs[1])).DurationSeconds, 2.9, 3.7);
            // The folder itself: earlier results are not done again.
            var again = await new ConverterService().ConvertFilesAsync(new[] { dir }, "flow:p");
            Assert.Equal(["a_ready (2).jpg", "b_ready (2).mp3"], again.Outputs.Select(Path.GetFileName));
            using var stop = new CancellationTokenSource();
            stop.Cancel();
            Assert.False((await new ConverterService().ConvertFilesAsync(new[] { photo }, "flow:p", ct: stop.Token)).Success);
            Assert.False((await new ConverterService().ConvertFilesAsync(new[] { photo }, "flow:gone")).Success);
        });
    }

    [Fact]
    public async Task ALongFilmIsSplitAndAShortOneIsNot()
    {
        if (Ffmpeg == null) return;
        await With([new() { Id = "t", Cover = 1, Size = "split" }], async dir =>
        {
            string big = Path.Combine(dir, "big.mp4"), small = Path.Combine(dir, "small.mp4");
            Assert.True((await Run("-f", "lavfi", "-i", "testsrc2=s=1280x720:r=25:d=20,noise=alls=40:allf=t", "-pix_fmt", "yuv420p", "-c:v", "libx264", "-preset", "ultrafast", "-b:v", "11000k", "-maxrate", "11000k", "-bufsize", "11000k", big)).Ok);
            await Film(small, 2);
            var r = await new ConverterService().ConvertFilesAsync(new[] { big, small }, "flow:t");
            log.WriteLine(r.Message);
            Assert.True(r.Success && r.Failed!.Count == 0, r.Message);
            var parts = Directory.GetFiles(r.Outputs[0]);
            log.WriteLine($"{new FileInfo(big).Length:N0} -> {string.Join(", ", parts.Select(p => new FileInfo(p).Length.ToString("N0")))}");
            Assert.InRange(parts.Length, 2, 3);
            Assert.All(parts, p => Assert.InRange(new FileInfo(p).Length, 1000, 20L << 20));
            Assert.Equal("small_ready.mp4", Path.GetFileName(r.Outputs[1]));
        });
    }

    [Fact]
    public async Task SpeechIsWrittenDownAndACorrectionIsUsed()
    {
        string speech = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Shamsa", "speech"), wav = Path.Combine(speech, "vosk-model-small-fa-0.42", "test", "test.wav");
        if (Ffmpeg == null || !File.Exists(wav)) { log.WriteLine("Persian speech package is not installed: not measured"); return; }
        string before = VoiceEngine.Parent;
        try
        {
            VoiceEngine.Parent = speech;
            await With([new() { Id = "b", Subtitle = 1 }, new() { Id = "f", Subtitle = 2 }], async dir =>
            {
                string video = Path.Combine(dir, "گفتگو.mp4"), srt = Path.Combine(dir, "گفتگو.srt"), silent = Path.Combine(dir, "silent.mp4");
                Assert.True((await Run("-f", "lavfi", "-i", "color=c=blue:s=640x360:r=25", "-i", wav, "-shortest", "-pix_fmt", "yuv420p", "-c:a", "aac", video)).Ok);
                await Film(silent, 2, "640x360", sound: false);
                var file = await new ConverterService().ConvertFilesAsync(new[] { video }, "flow:f");
                Assert.True(file.Success, file.Message);
                Assert.Equal(srt, Assert.Single(file.Outputs));
                log.WriteLine(File.ReadAllText(srt));
                const string mine = "1\r\n00:00:00,000 --> 00:00:02,000\r\nمتن اصلاح‌شده\r\n";
                File.WriteAllText(srt, mine);
                var r = await new ConverterService().ConvertFilesAsync(new[] { video }, "flow:b");
                Assert.True(r.Success, r.Message);
                Assert.Equal(mine, File.ReadAllText(srt));
                Assert.EndsWith("_ready.mp4", Assert.Single(r.Outputs));
                Assert.False((await new ConverterService().ConvertFilesAsync(new[] { silent }, "flow:f")).Success);
            });
        }
        finally { VoiceEngine.Parent = before; }
    }

    // ---------------------------------------------------------------- watched folder

    private static async Task Until(Func<bool> done, double seconds = 8)
    {
        for (int i = 0; i < seconds * 20 && !done(); i++) await Task.Delay(50);
        Assert.True(done());
    }

    [Fact]
    public async Task OnlyNewFilesOfTheFolderAreDoneOnce()
    {
        await With([], async dir =>
        {
            string inbox = Directory.CreateDirectory(Path.Combine(dir, "ورودی")).FullName;
            string P(string name) => Path.Combine(inbox, name);
            File.WriteAllText(P("old.jpg"), "old");
            var flow = new MediaWorkflow { Id = "w", Size = "eitaa", Watch = true, WatchFolder = inbox };
            MediaWorkflows.Save([flow]);
            if (FfmpegManager.GetFfmpegPath() == null) return;
            var done = new System.Collections.Concurrent.ConcurrentQueue<string>();
            Task Job(MediaWorkflow w, string f) { done.Enqueue(Path.GetFileName(f)); return Task.CompletedTask; }
            using (var watcher = new WorkflowWatcher(Job, TimeSpan.FromMilliseconds(60)))
            {
                watcher.Apply();
                await Task.Delay(400);
                File.WriteAllText(P("new.jpg"), "new picture"); File.WriteAllText(P("note.txt"), "x"); File.WriteAllText(P("film.mp4.crdownload"), "x");
                Directory.CreateDirectory(P(MediaWorkflows.ReadyFolder)); File.WriteAllText(Path.Combine(P(MediaWorkflows.ReadyFolder), "r.jpg"), "result");
                await Until(() => done.Count == 1);
                using (var writing = new FileStream(P("slow.jpg"), FileMode.Create, FileAccess.Write, FileShare.Read)) { writing.Write(new byte[10]); writing.Flush(); await Task.Delay(500); Assert.Single(done); } // still being copied
                await Until(() => done.Count == 2);
                File.Move(P("old.jpg"), P("renamed.jpg"));
                watcher.Apply();
                await Task.Delay(500);
                Assert.Equal(["new.jpg", "slow.jpg"], done);
            }
            File.WriteAllText(P("while-closed.jpg"), "arrived while the app was closed");
            using (var watcher = new WorkflowWatcher(Job, TimeSpan.FromMilliseconds(60)))
            {
                watcher.Apply();
                await Until(() => done.Count == 3);
                File.Delete(P("while-closed.jpg"));
                await Task.Delay(400);
                File.WriteAllText(P("while-closed.jpg"), "arrived while the app was closed");
                await Until(() => done.Count == 4);
                flow.Watch = false; MediaWorkflows.Save([flow]); watcher.Apply();
                File.WriteAllText(P("off.jpg"), "switched off");
                await Task.Delay(400);
                flow.Watch = true; MediaWorkflows.Save([flow]); watcher.Apply();
                await Task.Delay(500);
                Assert.Equal(4, done.Count); // what came while it was off counts as old
            }
        });
    }

    [Fact]
    public async Task ResultsOfTheFolderGoIntoTheReadyFolder()
    {
        if (Ffmpeg == null) return;
        await With([], async dir =>
        {
            MediaWorkflows.Save([new() { Id = "w", Crop = "11", Watch = true, WatchFolder = dir + "\\" }]);
            string photo = Path.Combine(dir, "a.png");
            Assert.True((await Run("-f", "lavfi", "-i", "testsrc2=s=400x300", "-frames:v", "1", "-update", "1", photo)).Ok);
            var r = await new ConverterService().ConvertFilesAsync(new[] { photo }, "flow:w");
            Assert.True(r.Success, r.Message);
            Assert.Equal(Path.Combine(dir, MediaWorkflows.ReadyFolder, "a.png"), Assert.Single(r.Outputs));
        });
    }

    // ---------------------------------------------------------------- menus and page

    [Fact]
    public async Task TheMenusOfferIt() => await With([.. Enumerable.Range(1, 9).Select(i => new MediaWorkflow { Id = "n" + i, Name = "کار " + i, Size = "eitaa" })], dir =>
    {
        string a = Path.Combine(dir, "a.mp4"), d = Path.Combine(dir, "d.pdf");
        File.WriteAllText(a, "x"); File.WriteAllText(d, "x");
        Assert.Contains(DonutMenuCatalog.Tools(new[] { a }).Items, i => i.Submenu == "flow");
        Assert.DoesNotContain(DonutMenuCatalog.Tools(new[] { d }).Items, i => i.Submenu == "flow");
        var ring = DonutMenuCatalog.Submenu("flow", new[] { a })!.Items;
        Assert.Equal(DonutMenuCatalog.MaxSlices, ring.Count);
        Assert.Equal("flow", ring[^1].Action);
        Assert.Contains("rotate", DonutMenuCatalog.Submenu("crop", new[] { a })!.Items.Select(i => i.Action));
        Assert.True(MediaActions.IsKnownAction("flow") && MediaActions.IsKnownAction("flow:n1"));
        Assert.Equal("کار 1", ConverterService.ActionLabel("flow:n1"));
        foreach (var ext in new[] { ".mp4", ".mp3", ".jpg" })
        {
            Assert.Contains(ExplorerMenu.EntriesFor(ext), e => e.Arguments.Contains("--action flow "));
            Assert.InRange(ExplorerMenu.EntriesFor(ext).Count, 1, 16);
            Assert.Equal(ExplorerMenu.EntriesFor(ext).Count, ExplorerMenu.EntriesFor(ext).Select(e => e.Id).Distinct().Count());
        }
        return Task.CompletedTask;
    });

    /// <summary>Pictures of the page (NEGAR_RENDER_DIR=folder).</summary>
    [Fact]
    public void RenderWorkflowPage()
    {
        if (Environment.GetEnvironmentVariable("NEGAR_RENDER_DIR") is not { Length: > 0 } output) return;
        DesktopThemeAndClockTests.RunSta(() =>
        {
            var application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            string dir = Directory.CreateTempSubdirectory().FullName;
            try
            {
                application.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/Shamsa;component/Themes/Dark.xaml", UriKind.Relative) });
                MediaWorkflows.Save([.. MediaWorkflows.Defaults(), new() { Id = "full", Name = "کانال مدرسه", Icon = "🏫", Subtitle = 1, Cover = 2, CoverSecond = 12.5, Speed = "1.5", Size = "split", Watch = true, WatchFolder = dir }]);
                foreach (var (id, width) in new[] { ("eitaa001", 1000), ("full", 760) })
                {
                    var page = new WorkflowPage();
                    page.Use([], id);
                    System.Windows.Documents.TextElement.SetFontFamily(page, (FontFamily)application.FindResource("UiFont"));
                    var host = new System.Windows.Controls.Grid { Background = ToolUi.Bg, Children = { page } };
                    host.Measure(new Size(width, 2000)); int height = (int)host.DesiredSize.Height;
                    host.Arrange(new Rect(0, 0, width, height)); host.UpdateLayout();
                    var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
                    bitmap.Render(host);
                    var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bitmap));
                    using var fs = File.Create(Path.Combine(output, $"flow-{id}.png")); png.Save(fs);
                }
            }
            finally { SettingsService.Current.Workflows = null; application.Shutdown(); Directory.Delete(dir, true); }
        });
    }
}
