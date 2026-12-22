using System.Diagnostics;
using System.IO;
using Shamsa.Services;
using Xunit;
using Xunit.Abstractions;

namespace Shamsa.Tests;

[Collection("Hub UI")]
public class CompressionTests(ITestOutputHelper log)
{
    private static readonly string? Ffmpeg = Environment.GetEnvironmentVariable("NEGAR_FFMPEG") is { Length: > 0 } f && File.Exists(f) ? f : FfmpegManager.GetFfmpegPath();

    private static MediaMeta Meta(double minutes, long mb, int w = 1920, int h = 1080) => new(w, h, minutes * 60, mb << 20);

    [Fact]
    public void ASizeLimitNeverBlowsUpASmallerVideo()
    {
        var o = new CompressionSettings { TargetVideoSizeMb = 25 };
        Assert.Equal(0, ConverterService.PlanVideo(o, Meta(2, 12), null).VideoKbps); // by quality
        var plan = ConverterService.PlanVideo(o, Meta(2, 200), null);
        Assert.InRange((plan.VideoKbps + plan.AudioKbps) * 1000.0 / 8 * 120, 20e6, 25 * 1048576);
    }

    [Fact]
    public void ATightLimitMakesThePictureSmaller()
    {
        var o = new CompressionSettings { TargetVideoSizeMb = 10, ResolutionMode = 0 };
        Assert.Equal(0, ConverterService.PlanVideo(o, Meta(0.2, 80), null).MaxSide);
        var meta = Meta(10, 900);
        var plan = ConverterService.PlanVideo(o, meta, null);
        Assert.InRange(plan.MaxSide, 360, 640);
        var args = ConverterService.BuildArguments("compress", "a.mp4", "b.mp4", o, meta);
        Assert.Contains(args, a => a.Contains($"min({plan.MaxSide},iw)"));
        var est = ConverterService.EstimateCompressedOutput("a.mp4", meta, o);
        Assert.Equal(plan.MaxSide, est.OutWidth);
        Assert.InRange(est.EstimatedBytes, 7L << 20, 10L << 20);
    }

    [Fact]
    public void AnAnimationStaysAnAnimation()
    {
        foreach (int mode in new[] { 0, 1, 2, 3 })
        {
            var o = new CompressionSettings { ImageFormatMode = mode };
            Assert.Equal(".webp", ConverterService.GetOutputSpec("a.gif", "compress", o).Extension);
            Assert.DoesNotContain("-frames:v", ConverterService.BuildArguments("compress", "a.gif", "b.webp", o, default(MediaMeta)));
        }
    }

    [Fact]
    public void AGuessIsNeverLargerThanTheOriginal()
    {
        foreach (var name in new[] { "a.mp3", "a.jpg", "a.mp4", "a.pdf", "a.bin" })
            Assert.InRange(ConverterService.EstimateCompressedOutput(name, new MediaMeta(4000, 3000, 3600, 100_000), new CompressionSettings { QualityPercent = 95 }).EstimatedBytes, 1, 100_000);
    }

    // ---- with the real encoder

    private async Task CheckAsync(string source, string[] make, CompressionSettings opts, double tolerance)
    {
        if (Ffmpeg == null) { log.WriteLine("FFmpeg is not installed: not measured"); return; }
        string dir = Directory.CreateTempSubdirectory().FullName, file = Path.Combine(dir, source), output = Path.Combine(dir, "out");
        bool gpu = SettingsService.Current.HardwareEncoding;
        SettingsService.Current.HardwareEncoding = false; // the same encoder on every machine
        try
        {
            var made = await ConverterService.RunFfmpegAsync(Ffmpeg, new List<string>(make) { file }.Prepend("-y").Prepend("-nostdin").ToList(), null, default);
            Assert.True(made.Ok, made.Error);
            var watch = Stopwatch.StartNew();
            var est = await CompressionEstimator.MeasureAsync(file, opts);
            long took = watch.ElapsedMilliseconds;
            Assert.True(est.Measured);
            var meta = MediaProbeService.GetMediaMeta(file);
            long guess = ConverterService.EstimateCompressedOutput(file, meta, opts).EstimatedBytes;
            output += est.OutputExtension;
            var streams = await FfmpegProbe.ProbeAsync(Ffmpeg, file);
            var run = await ConverterService.RunFfmpegAsync(Ffmpeg, ConverterService.BuildArguments("compress", file, output, opts, meta, streams), null, default);
            Assert.True(run.Ok, run.Error);
            long real = new FileInfo(output).Length;
            log.WriteLine($"{source}: original {est.OrigBytes:N0}, real {real:N0}, measured {est.EstimatedBytes:N0} ({(double)est.EstimatedBytes / real:P0}) in {took} ms, old-style guess {guess:N0} ({(double)guess / real:P0})");
            Assert.InRange((double)est.EstimatedBytes / real, 1 - tolerance, 1 + tolerance);
            Assert.True(CompressionEstimator.TryGetCached(file, opts, out _));
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddHours(-3));
            Assert.False(CompressionEstimator.TryGetCached(file, opts, out _)); // a changed file is measured again
        }
        finally { SettingsService.Current.HardwareEncoding = gpu; Directory.Delete(dir, true); }
    }

    [Fact]
    public Task MeasuredPhotoIsExact() => CheckAsync("photo.jpg", new[] { "-f", "lavfi", "-i", "testsrc2=s=1600x1200:r=1:d=1,noise=alls=14", "-frames:v", "1", "-update", "1", "-q:v", "2" }, new CompressionSettings(), 0.001);

    [Fact]
    public Task MeasuredSoundIsClose() => CheckAsync("sound.wav", new[] { "-f", "lavfi", "-i", "anoisesrc=d=90:c=pink:a=0.4" }, new CompressionSettings { AudioFormatMode = 2, AudioKbps = 48 }, 0.10);

    /// <summary>Calm, busy and noisy parts in one clip: a fixed formula cannot know this.</summary>
    [Fact]
    public Task MeasuredVideoIsClose() => CheckAsync("clip.mp4", new[]
    {
        "-f", "lavfi", "-i", "testsrc2=s=640x360:r=30:d=16", "-f", "lavfi", "-i", "mandelbrot=s=640x360:r=30,trim=duration=14",
        "-f", "lavfi", "-i", "color=c=gray:s=640x360:r=30:d=14,noise=alls=14:allf=t", "-f", "lavfi", "-i", "sine=f=300:d=44",
        "-filter_complex", "[0:v]setsar=1,format=yuv420p[a];[1:v]setsar=1,format=yuv420p[b];[2:v]setsar=1,format=yuv420p[c];[a][b][c]concat=n=3:v=1:a=0[v]",
        "-map", "[v]", "-map", "3:a", "-c:v", "libx264", "-preset", "veryfast", "-crf", "18", "-c:a", "aac"
    }, new CompressionSettings { ResolutionMode = 0 }, 0.30);

    [Fact]
    public async Task ALimitIsKeptAndAGifKeepsMoving()
    {
        if (Ffmpeg == null) return;
        string dir = Directory.CreateTempSubdirectory().FullName, file = Path.Combine(dir, "noise.mp4"), gif = Path.Combine(dir, "a.gif");
        bool gpu = SettingsService.Current.HardwareEncoding;
        SettingsService.Current.HardwareEncoding = false;
        try
        {
            var a = await ConverterService.RunFfmpegAsync(Ffmpeg, new List<string> { "-y", "-nostdin", "-f", "lavfi", "-i", "testsrc2=s=640x360:r=25:d=12,noise=alls=30:allf=t", "-c:v", "libx264", "-preset", "ultrafast", "-crf", "20", file }, null, default);
            var b = await ConverterService.RunFfmpegAsync(Ffmpeg, new List<string> { "-y", "-nostdin", "-f", "lavfi", "-i", "testsrc2=s=160x120:r=10:d=1", gif }, null, default);
            Assert.True(a.Ok && b.Ok, a.Error + b.Error);
            Assert.True(new FileInfo(file).Length > 3 << 20);
            var converter = new ConverterService();
            var r = await converter.ConvertFilesAsync(new[] { file }, "compress", compressionOverride: new CompressionSettings { TargetVideoSizeMb = 2, ResolutionMode = 0 });
            Assert.True(r.Success, r.Message);
            long size = new FileInfo(Assert.Single(r.Outputs)).Length;
            log.WriteLine($"limit 2 MB: {new FileInfo(file).Length:N0} -> {size:N0}");
            Assert.InRange(size, 1 << 20, 2 << 20);

            string webp = Path.Combine(dir, "a.webp");
            var g = await ConverterService.RunFfmpegAsync(Ffmpeg, ConverterService.BuildArguments("compress", gif, webp, new CompressionSettings(), default(MediaMeta)), null, default);
            Assert.True(g.Ok, g.Error);
            Assert.Contains("ANMF", System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(webp)));
        }
        finally { SettingsService.Current.HardwareEncoding = gpu; Directory.Delete(dir, true); }
    }

    [Theory]
    [InlineData("photo.jpg", 0, 90)]
    [InlineData("clip.mp4", 0, 0)]
    [InlineData("clip.mp4", 3, 0)] // square crop: both sides are cropped alike
    public async Task BeforeAndAfterShowTheSamePicture(string name, int aspect, int measured)
    {
        if (Ffmpeg == null) { log.WriteLine("FFmpeg is not installed: not measured"); return; }
        string dir = Directory.CreateTempSubdirectory().FullName, file = Path.Combine(dir, name);
        bool gpu = SettingsService.Current.HardwareEncoding;
        SettingsService.Current.HardwareEncoding = false;
        try
        {
            string[] make = name.EndsWith(".jpg") ? ["-frames:v", "1", "-update", "1", "-q:v", "1"] : ["-t", "6", "-pix_fmt", "yuv420p", "-crf", "10"];
            var made = await ConverterService.RunFfmpegAsync(Ffmpeg, new List<string> { "-nostdin", "-y", "-f", "lavfi", "-i", "testsrc2=s=1280x720:r=30" }.Concat(make).Append(file).ToList(), null, default);
            Assert.True(made.Ok, made.Error);
            var written = File.GetLastWriteTimeUtc(file);

            async Task<double> Difference(int quality, double position)
            {
                var o = new CompressionSettings { Preset = 4, QualityPercent = quality, AspectMode = aspect };
                var pair = await QualityPreview.CreateAsync(file, o, position, default);
                Assert.Equal(new FileInfo(file).Length, pair.OriginalBytes);
                Assert.Equal(measured > 0, pair.AfterBytes > 0);
                Assert.Equal((double)pair.Before.PixelWidth / pair.Before.PixelHeight, (double)pair.After.PixelWidth / pair.After.PixelHeight, 2);
                if (aspect == 3) Assert.Equal(pair.Before.PixelWidth, pair.Before.PixelHeight);
                byte[] Small(System.Windows.Media.Imaging.BitmapSource b)
                {
                    var t = new System.Windows.Media.Imaging.TransformedBitmap(new System.Windows.Media.Imaging.FormatConvertedBitmap(b, System.Windows.Media.PixelFormats.Bgr32, null, 0), new System.Windows.Media.ScaleTransform(320.0 / b.PixelWidth, 180.0 / b.PixelHeight));
                    var px = new byte[t.PixelWidth * 4 * t.PixelHeight]; t.CopyPixels(px, t.PixelWidth * 4, 0); return px;
                }
                byte[] x = Small(pair.Before), y = Small(pair.After);
                Assert.Equal(x.Length, y.Length);
                return x.Zip(y, (p, q) => (double)Math.Abs(p - q)).Average();
            }
            double low = await Difference(15, .5), high = await Difference(95, .5), end = await Difference(80, 1);
            log.WriteLine($"{name}/{aspect}: quality 15 → {low:0.00}, 95 → {high:0.00}, last moment → {end:0.00}");
            Assert.InRange(high, 0, 6);
            Assert.InRange(end, 0, 8);
            Assert.True(high < low);
            Assert.Equal(written, File.GetLastWriteTimeUtc(file));
            Assert.Single(Directory.GetFiles(dir)); // nothing is left next to the user's file
        }
        finally { SettingsService.Current.HardwareEncoding = gpu; Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task OtherFilesAreMeasuredAsZip()
    {
        string file = Path.GetTempFileName(), text = Path.ChangeExtension(file, ".log");
        try
        {
            File.WriteAllText(text, string.Concat(Enumerable.Range(0, 60_000).Select(i => $"line {i} value {i * 7919 % 10007}\n")));
            var est = await CompressionEstimator.MeasureAsync(text, new CompressionSettings());
            using var ms = new MemoryStream();
            using (var zip = new System.IO.Compression.ZipArchive(ms, System.IO.Compression.ZipArchiveMode.Create, true))
            using (var s = zip.CreateEntry(Path.GetFileName(text), System.IO.Compression.CompressionLevel.SmallestSize).Open()) s.Write(File.ReadAllBytes(text));
            Assert.True(est.Exact);
            Assert.InRange((double)est.EstimatedBytes / ms.Length, 0.98, 1.02);
        }
        finally { File.Delete(file); File.Delete(text); }
    }
}
