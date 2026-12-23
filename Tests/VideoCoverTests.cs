using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Shamsa.Services;
using Shamsa.Views;
using Xunit;
using Xunit.Abstractions;

namespace Shamsa.Tests;

[Collection("Hub UI")]
public class VideoCoverTests(ITestOutputHelper log)
{
    private static readonly string? Ffmpeg = Environment.GetEnvironmentVariable("NEGAR_FFMPEG") is { Length: > 0 } f && File.Exists(f) ? f : FfmpegManager.GetFfmpegPath();

    private static async Task Run(params string[] args)
    {
        var r = await ConverterService.RunFfmpegAsync(Ffmpeg!, [.. new[] { "-nostdin", "-y" }, .. args], null, default);
        Assert.True(r.Ok, r.Error);
    }

    /// <summary>Two seconds of black, then blue; the picture is red.</summary>
    private static async Task MakeAsync(string video, string picture, params string[] codec)
    {
        await Run([.. new[] { "-f", "lavfi", "-i", "color=c=black:s=320x180:r=25:d=2", "-f", "lavfi", "-i", "color=c=blue:s=320x180:r=25:d=2", "-f", "lavfi", "-i", "sine=f=300:d=4",
            "-filter_complex", "[0:v][1:v]concat=n=2:v=1:a=0,format=yuv420p[v]", "-map", "[v]", "-map", "2:a" }, .. codec, video]);
        await Run("-f", "lavfi", "-i", "color=c=red:s=200x400", "-frames:v", "1", "-update", "1", picture);
    }

    private static async Task<Color> PixelAsync(string file, string map, double at, string dir)
    {
        string png = Path.Combine(dir, Guid.NewGuid().ToString("N") + ".png");
        await Run("-ss", at.ToString(System.Globalization.CultureInfo.InvariantCulture), "-i", file, "-map", map, "-frames:v", "1", "-update", "1", png);
        var bmp = new BitmapImage();
        bmp.BeginInit(); bmp.CacheOption = BitmapCacheOption.OnLoad; bmp.UriSource = new Uri(png); bmp.EndInit();
        var px = new byte[4];
        new FormatConvertedBitmap(bmp, PixelFormats.Bgra32, null, 0).CopyPixels(new Int32Rect(bmp.PixelWidth / 2, bmp.PixelHeight / 2, 1, 1), px, 4, 0);
        return Color.FromRgb(px[2], px[1], px[0]);
    }
    private static bool Red(Color c) => c is { R: > 180, G: < 70, B: < 70 };
    private static bool Blue(Color c) => c is { B: > 180, R: < 70, G: < 70 };
    private static bool Black(Color c) => c is { R: < 40, G: < 40, B: < 40 };

    [Theory]
    [InlineData("فیلم من.mp4", false, ".mp4", "-c:v", "libx264", "-c:a", "aac")]
    [InlineData("clip.mp4", true, ".mp4", "-c:v", "libx264", "-c:a", "aac")]
    [InlineData("new.mov", false, ".mp4", "-c:v", "libx265", "-c:a", "aac")]
    [InlineData("old.avi", false, ".mp4", "-c:v", "mjpeg", "-c:a", "pcm_s16le")] // does not fit into an MP4: encoded
    [InlineData("web.webm", true, ".mp4", "-c:v", "libvpx", "-c:a", "libopus")]
    [InlineData("film.mkv", false, ".mkv", "-c:v", "libx264", "-c:a", "aac")]
    public async Task ACoverIsAttachedAndTheFilmStaysTheSame(string name, bool firstFrame, string extension, params string[] codec)
    {
        if (Ffmpeg == null) { log.WriteLine("FFmpeg is not installed: not measured"); return; }
        string dir = Directory.CreateTempSubdirectory().FullName, video = Path.Combine(dir, name), picture = Path.Combine(dir, "عکس.png");
        try
        {
            await MakeAsync(video, picture, codec);
            var original = File.ReadAllBytes(video);
            foreach (string? image in new[] { picture, null })
            {
                var r = await VideoCover.ApplyAsync(new CoverRequest(video, 3, image, firstFrame), null, default);
                Assert.True(r.Success, r.Message);
                string output = Assert.Single(r.Outputs);
                Assert.Equal(extension, Path.GetExtension(output));
                Assert.Contains("_cover", output);
                var streams = await FfmpegProbe.ProbeAsync(Ffmpeg, output);
                Assert.InRange(streams.DurationSeconds, 3.9, 4.2);
                Assert.True(streams.HasAudio);
                Assert.Equal((320, 180), (streams.Width, streams.Height));
                // the attached picture is the second video stream
                var cover = await PixelAsync(output, "0:v:1", 0, dir);
                Assert.True(image != null ? Red(cover) : Blue(cover), $"cover {cover}");
                var opening = await PixelAsync(output, "0:v:0", 0, dir);
                Assert.True(!firstFrame ? Black(opening) : image != null ? Red(opening) : Blue(opening), $"opening {opening}");
                Assert.True(Black(await PixelAsync(output, "0:v:0", 0.4, dir)));
                Assert.True(Blue(await PixelAsync(output, "0:v:0", 3, dir)));
                if (extension == ".mp4" && image != null)
                    log.WriteLine($"{name}: Windows shows {(ShellThumbnailService.TryGetShellImage(output, 96, thumbnailOnly: true) is { } t ? Middle(t).ToString() : "nothing")}");
            }
            Assert.Equal(original, File.ReadAllBytes(video));
        }
        finally { Directory.Delete(dir, true); }
    }

    private static Color Middle(BitmapSource b)
    {
        var px = new byte[4];
        new FormatConvertedBitmap(b, PixelFormats.Bgra32, null, 0).CopyPixels(new Int32Rect(b.PixelWidth / 2, b.PixelHeight / 2, 1, 1), px, 4, 0);
        return Color.FromRgb(px[2], px[1], px[0]);
    }

    /// <summary>Phones store upright films lying down with a "turn me" note: the cover must stand upright too, and an old cover is replaced.</summary>
    [Fact]
    public async Task ATurnedFilmAndAnOldCoverAreHandled()
    {
        if (Ffmpeg == null) return;
        string dir = Directory.CreateTempSubdirectory().FullName, flat = Path.Combine(dir, "flat.mp4"), video = Path.Combine(dir, "phone.mp4"), picture = Path.Combine(dir, "p.png");
        try
        {
            await MakeAsync(flat, picture, "-c:v", "libx264", "-c:a", "aac");
            await Run("-display_rotation", "90", "-i", flat, "-c", "copy", video);
            foreach (bool first in new[] { false, true })
            {
                var one = await VideoCover.ApplyAsync(new CoverRequest(video, 3, null, first), null, default);
                Assert.True(one.Success, one.Message);
                string png = Path.Combine(dir, first + ".png"), film = Path.Combine(dir, first + "f.png");
                await Run("-i", one.Outputs[0], "-map", "0:v:1", "-frames:v", "1", "-update", "1", png);
                await Run("-i", one.Outputs[0], "-map", "0:v:0", "-frames:v", "1", "-update", "1", film);
                Assert.Equal((180, 320), VideoCover.SizeOf(png));
                Assert.Equal((180, 320), VideoCover.SizeOf(film));
                var again = await VideoCover.ApplyAsync(new CoverRequest(one.Outputs[0], 0, picture, false), null, default);
                Assert.True(again.Success, again.Message);
                Assert.True(Red(await PixelAsync(again.Outputs[0], "0:v:1", 0, dir)));
                await Assert.ThrowsAnyAsync<Exception>(() => Run("-i", again.Outputs[0], "-map", "0:v:2", "-f", "null", "-"));
            }
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task CancellingAndBrokenPicturesLeaveNothingBehind()
    {
        if (Ffmpeg == null) return;
        string dir = Directory.CreateTempSubdirectory().FullName, video = Path.Combine(dir, "a.mp4"), picture = Path.Combine(dir, "p.png"), broken = Path.Combine(dir, "b.jpg");
        try
        {
            await MakeAsync(video, picture, "-c:v", "libx264", "-c:a", "aac");
            File.WriteAllText(broken, "not a picture");
            Assert.False((await VideoCover.ApplyAsync(new CoverRequest(video, 1, broken, true), null, default)).Success);
            Assert.False((await VideoCover.ApplyAsync(new CoverRequest(video, 1, picture, true), null, new CancellationToken(true))).Success);
            Assert.True((await VideoCover.ApplyAsync(new CoverRequest(video, 999, null, false), null, default)).Success); // behind the end
            Assert.Equal(4, Directory.GetFiles(dir).Length);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void TheCoverToolIsOfferedForOneVideo()
    {
        string dir = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string a = Path.Combine(dir, "a.mp4"), b = Path.Combine(dir, "b.mp4"), c = Path.Combine(dir, "c.jpg");
            foreach (var f in new[] { a, b, c }) File.WriteAllText(f, "x");
            Assert.Contains("cover", DonutMenuCatalog.Tools(new[] { a }).Items.Select(i => i.Action));
            Assert.DoesNotContain("cover", DonutMenuCatalog.Tools(new[] { a, b }).Items.Select(i => i.Action));
            Assert.False(ConverterService.IsApplicable(new[] { c }, "cover"));
            Assert.True(MediaActions.IsKnownAction("cover"));
            Assert.Contains(ExplorerMenu.EntriesFor(".mp4"), e => e.Arguments.Contains("--action cover"));
        }
        finally { Directory.Delete(dir, true); }
        Assert.Equal(0, VideoCoverWindow.Contrast(new WriteableBitmap(8, 8, 96, 96, PixelFormats.Bgr24, null)));
    }

    /// <summary>Pictures of the window with a frame and with another picture (NEGAR_RENDER_DIR=folder).</summary>
    [Fact]
    public void RenderCoverWindow()
    {
        if (Environment.GetEnvironmentVariable("NEGAR_RENDER_DIR") is not { Length: > 0 } output || Ffmpeg == null) return;
        DesktopThemeAndClockTests.RunSta(() =>
        {
            string dir = Directory.CreateTempSubdirectory().FullName, video = Path.Combine(dir, "سفر شمال.mp4"), picture = Path.Combine(dir, "پوستر.png");
            var application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            try
            {
                application.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/Shamsa;component/Themes/Dark.xaml", UriKind.Relative) });
                System.Threading.SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext());
                Task.Run(async () =>
                {
                    await Run("-f", "lavfi", "-i", "color=c=black:s=1280x720:r=25:d=2", "-f", "lavfi", "-i", "mandelbrot=s=1280x720:r=25,trim=duration=6", "-filter_complex", "[0:v]setsar=1,format=yuv420p[a];[1:v]setsar=1,format=yuv420p[b];[a][b]concat=n=2:v=1:a=0", "-preset", "ultrafast", video);
                    await Run("-f", "lavfi", "-i", "testsrc2=s=600x900", "-frames:v", "1", "-update", "1", picture);
                }).GetAwaiter().GetResult();
                void Wait(Func<bool> done)
                {
                    for (int i = 0; i < 120 && !done(); i++)
                    {
                        var frame = new System.Windows.Threading.DispatcherFrame();
                        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
                        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
                        timer.Start();
                        System.Windows.Threading.Dispatcher.PushFrame(frame);
                    }
                }
                var w = new VideoCoverWindow(video);
                var content = UiHost.TakeContent(w)!;
                System.Windows.Documents.TextElement.SetFontFamily(content, (FontFamily)application.FindResource("UiFont"));
                var host = new System.Windows.Controls.Grid { Background = ToolUi.Bg, Children = { content } };
                void Save(string name)
                {
                    for (int i = 0; i < 2; i++) { host.Measure(new Size(844, 720)); host.Arrange(new Rect(0, 0, 844, 720)); host.UpdateLayout(); }
                    var bitmap = new RenderTargetBitmap(844, 720, 96, 96, PixelFormats.Pbgra32);
                    bitmap.Render(host);
                    var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bitmap));
                    using var fs = File.Create(Path.Combine(output, name + ".png")); png.Save(fs);
                }
                Save("cover-empty");
                var ready = w.InitializeAsync();
                Wait(() => ready.IsCompleted);
                Assert.True(ready.IsCompletedSuccessfully, ready.Exception?.ToString());
                Save("cover-frame");
                w.UseImage(picture); // shown a moment later, like after a click
                var until = DateTime.UtcNow.AddSeconds(4);
                Wait(() => DateTime.UtcNow > until);
                Save("cover-picture");
                w.Close();
            }
            finally { application.Shutdown(); Directory.Delete(dir, true); }
        });
    }
}
