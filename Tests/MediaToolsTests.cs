using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Shamsa.Services;
using Shamsa.Views;
using Xunit;

namespace Shamsa.Tests;

/// <summary>Radial menu choices, FFmpeg argument building and the document tools.</summary>
[Collection("MediaSettings")]
public class MediaToolsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "negar-media-tests-" + Guid.NewGuid().ToString("N"));

    public MediaToolsTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private string Touch(string name, int bytes = 64)
    {
        string path = Path.Combine(_dir, name);
        File.WriteAllBytes(path, new byte[bytes]);
        return path;
    }

    private static IEnumerable<string> Actions(DonutFace face) => face.Items.Select(i => i.IsSubmenu ? "sub:" + i.Submenu : i.Action);

    // ------------------------------------------------------------------ radial menu

    [Fact]
    public void ImageMenuNeverOffersVideoConversions()
    {
        var files = new[] { Touch("photo.jpg") };
        var primary = DonutMenuCatalog.Primary(files);
        var convert = DonutMenuCatalog.Submenu("convert", files)!;

        Assert.Equal(DonutSelection.Image, DonutMenuCatalog.Classify(files));
        Assert.DoesNotContain("mp4", Actions(primary));
        Assert.DoesNotContain("trim", Actions(primary));
        Assert.Contains("pdf", Actions(primary));       // alternative that fits a photo
        Assert.Contains("sub:compress", Actions(primary));
        Assert.DoesNotContain("mp4", Actions(convert));
        Assert.DoesNotContain("jpg", Actions(convert)); // already JPG
        Assert.Contains("webp", Actions(convert));
    }

    [Fact]
    public void VideoMenuHasTrimForOneFileOnly()
    {
        var one = new[] { Touch("clip.mp4") };
        var two = new[] { one[0], Touch("clip2.mkv") };

        Assert.Contains("trim", Actions(DonutMenuCatalog.Primary(one)));
        Assert.DoesNotContain("trim", Actions(DonutMenuCatalog.Primary(two)));
        Assert.Contains("sub:audio", Actions(DonutMenuCatalog.Primary(one)));
        Assert.DoesNotContain("mp4", Actions(DonutMenuCatalog.Submenu("convert", one)!));
        Assert.Contains("mute", Actions(DonutMenuCatalog.Tools(one)));
    }

    [Fact]
    public void AudioMenuOffersAudioToolsOnly()
    {
        var files = new[] { Touch("song.mp3") };
        var actions = Actions(DonutMenuCatalog.Primary(files)).ToList();
        Assert.Contains("trim", actions);
        Assert.Contains("normalize", actions);
        Assert.DoesNotContain("gif", actions);
        Assert.DoesNotContain("mp3", Actions(DonutMenuCatalog.Submenu("convert", files)!));
        Assert.Equal(6, DonutMenuCatalog.Submenu("compress", files)!.Items.Count); // with Eitaa
    }

    [Fact]
    public void CompressIsOfferedForDocumentsAndOtherFiles()
    {
        foreach (var name in new[] { "report.pdf", "letter.docx", "notes.txt", "setup.exe" })
        {
            var files = new[] { Touch(name) };
            Assert.Contains("sub:compress", Actions(DonutMenuCatalog.Primary(files)));
            Assert.True(ConverterService.IsSupported(files[0], "compress"), name);
        }
        Assert.False(ConverterService.IsSupported(Touch("backup.zip"), "compress"));
        Assert.Equal(3, DonutMenuCatalog.Submenu("compress", new[] { Touch("a.pdf") })!.Items.Count);
    }

    [Fact]
    public void PdfMergeNeedsTwoPdfs()
    {
        var one = new[] { Touch("a.pdf") };
        var two = new[] { one[0], Touch("b.pdf") };
        Assert.DoesNotContain("pdfmerge", Actions(DonutMenuCatalog.Primary(one)));
        Assert.Contains("pdfmerge", Actions(DonutMenuCatalog.Primary(two)));
        Assert.Contains("pdfimages", Actions(DonutMenuCatalog.Primary(one)));
    }

    [Fact]
    public void MenusStayWithinTheRingSize()
    {
        var samples = new[] { "a.mp4", "a.png", "a.gif", "a.mp3", "a.pdf", "a.docx", "a.bin" };
        foreach (var s in samples)
        {
            var files = new[] { Touch(s) };
            Assert.InRange(DonutMenuCatalog.Primary(files).Items.Count, 3, DonutMenuCatalog.MaxSlices);
            foreach (var id in new[] { "compress", "convert", "audio", "resize" })
                if (DonutMenuCatalog.Submenu(id, files) is { } sub) Assert.InRange(sub.Items.Count, 1, DonutMenuCatalog.MaxSlices);
        }
    }

    // ------------------------------------------------------------------ actions & arguments

    [Fact]
    public void ActionPresetsAreParsedAndApplied()
    {
        Assert.Equal(("compress", "v720"), ConverterService.ParseAction("Compress:V720"));
        var baseline = new CompressionSettings { QualityPercent = 75, ResolutionMode = 0 };
        var hevc = ConverterService.ApplyPreset(baseline, "hevc");
        Assert.Equal(1, hevc.VideoCodec);
        Assert.Equal(0, baseline.VideoCodec); // the saved settings are never changed
        Assert.Equal(10, ConverterService.ApplyPreset(baseline, "mb10").TargetVideoSizeMb);
        Assert.Equal(2, ConverterService.ApplyPreset(baseline, "opus48").AudioFormatMode);
        Assert.Equal(2, ConverterService.ApplyPreset(baseline, "max").DocumentLevel);
        Assert.Equal((854, 480), ConverterService.ComputeTargetDimensions(1920, 1080, FileKind.Video, ConverterService.ApplyPreset(baseline, "v480")));
    }

    [Fact]
    public void OutputNamesFollowTheAction()
    {
        var opts = new CompressionSettings();
        string pdf = Touch("doc.pdf");
        Assert.EndsWith("doc_small.pdf", ConverterService.GetOutputPath(pdf, "compress:max", opts));
        Assert.EndsWith("notes.zip", ConverterService.GetOutputPath(Touch("notes.txt"), "compress", opts));
        Assert.EndsWith("clip_frame.jpg", ConverterService.GetOutputPath(Touch("clip.mp4"), "jpg", opts));
        Assert.EndsWith("clip2_muted.mp4", ConverterService.GetOutputPath(Touch("clip2.mp4"), "mute", opts));
        Assert.EndsWith("old_muted.mp4", ConverterService.GetOutputPath(Touch("old.avi"), "mute", opts));
        opts.AudioFormatMode = 2;
        Assert.EndsWith("song_small.opus", ConverterService.GetOutputPath(Touch("song.wav"), "compress", opts));
    }

    [Fact]
    public void RemuxIsUsedOnlyWhenCodecsFit()
    {
        var h264 = new MediaStreams(10, "h264", "aac", 640, 360);
        var vp9 = new MediaStreams(10, "vp9", "opus", 640, 360);
        Assert.NotNull(ConverterService.BuildRemuxArguments("mp4", "in.mkv", "out.mp4", h264));
        Assert.Null(ConverterService.BuildRemuxArguments("mp4", "in.webm", "out.mp4", new MediaStreams(10, "vp9", "vorbis", 1, 1)));
        Assert.NotNull(ConverterService.BuildRemuxArguments("webm", "in.mkv", "out.webm", vp9));
        Assert.NotNull(ConverterService.BuildRemuxArguments("m4a", "in.mp4", "out.m4a", h264));
        Assert.Null(ConverterService.BuildRemuxArguments("m4a", "in.mkv", "out.m4a", vp9));
    }

    [Fact]
    public void JpgFromTransparentImageIsFlattened()
    {
        var args = ConverterService.BuildArguments("jpg", "logo.png", "logo.jpg", new CompressionSettings(), default);
        Assert.Contains(ConverterService.FlattenFilter, args);
        var fromJpg = ConverterService.BuildArguments("jpg", "a.jpeg", "a.jpg", new CompressionSettings(), default);
        Assert.DoesNotContain(ConverterService.FlattenFilter, fromJpg);
    }

    [Fact]
    public void TrimArgumentsMatchTheMode()
    {
        var streams = new MediaStreams(60, "h264", "aac", 640, 360);
        var fast = ConverterService.BuildTrimArguments("in.mp4", "out.mp4", new TrimRequest(5, 15, Precise: false), streams);
        Assert.Contains("copy", fast);
        Assert.Equal("5", fast[fast.IndexOf("-ss") + 1]);
        Assert.Equal("10", fast[fast.IndexOf("-t") + 1]);

        var cut = ConverterService.BuildTrimArguments("in.mp4", "out.mp4", new TrimRequest(5, 15, Precise: true, RemoveSelection: true), streams);
        string graph = cut[cut.IndexOf("-filter_complex") + 1];
        Assert.Contains("concat=n=2:v=1:a=1", graph);

        var silentVideo = new MediaStreams(60, "h264", null, 640, 360);
        var cutSilent = ConverterService.BuildTrimArguments("in.mp4", "out.mp4", new TrimRequest(0, 15, true, RemoveSelection: true), silentVideo);
        Assert.Contains("concat=n=1:v=1:a=0", cutSilent[cutSilent.IndexOf("-filter_complex") + 1]);

        string avi = Touch("in.avi");
        Assert.EndsWith("in_trim.mp4", ConverterService.GetTrimOutputPath(avi, new TrimRequest(1, 2, Precise: true), streams));
        Assert.EndsWith("in_trim.avi", ConverterService.GetTrimOutputPath(avi, new TrimRequest(1, 2, Precise: false), streams));
    }

    [Fact]
    public void ProbeParsesFfmpegStreamSummary()
    {
        const string text = """
          Duration: 00:01:02.50, start: 0.000000, bitrate: 873 kb/s
          Stream #0:0[0x1](und): Video: h264 (High) (avc1 / 0x31637661), yuv420p(progressive), 1280x720 [SAR 1:1 DAR 16:9], 869 kb/s, 30 fps
          Stream #0:1[0x2](und): Audio: aac (LC) (mp4a / 0x6134706D), 44100 Hz, stereo, fltp, 128 kb/s
        """;
        var s = FfmpegProbe.Parse(text);
        Assert.Equal(62.5, s.DurationSeconds, 2);
        Assert.Equal("h264", s.VideoCodec);
        Assert.Equal("aac", s.AudioCodec);
        Assert.Equal((1280, 720), (s.Width, s.Height));

        var mp3 = FfmpegProbe.Parse("  Duration: 00:00:20.00\n  Stream #0:0: Audio: mp3, 44100 Hz\n  Stream #0:1: Video: mjpeg (Baseline), yuvj420p, 500x500, 90k tbr (attached pic)\n");
        Assert.False(mp3.HasVideo); // cover art is not a video
        Assert.Equal("mp3", mp3.AudioCodec);
    }

    [Theory]
    [InlineData("1:05.5", 65.5)]
    [InlineData("۰۱:۰۲", 62)]
    [InlineData("1:00:00", 3600)]
    [InlineData("42", 42)]
    public void TimeFieldsAcceptCommonFormats(string text, double expected)
    {
        Assert.True(ToolUi.TryParseTime(text, out double v));
        Assert.Equal(expected, v, 3);
        Assert.Equal(expected, ToolUi.TryParseTime(ToolUi.FormatTime(expected), out double back) ? back : -1, 1);
    }

    // ------------------------------------------------------------------ document tools (no FFmpeg needed)

    private string MakeNoisyJpeg(string name, int w, int h)
    {
        var rnd = new Random(7);
        var px = new byte[w * h * 3];
        rnd.NextBytes(px);
        var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Rgb24, null, px, w * 3);
        var enc = new JpegBitmapEncoder { QualityLevel = 97 };
        enc.Frames.Add(BitmapFrame.Create(bmp));
        string path = Path.Combine(_dir, name);
        using var fs = File.Create(path);
        enc.Save(fs);
        return path;
    }

    private string MakeTransparentPng(string name)
    {
        int w = 64, h = 64;
        var px = new byte[w * h * 4]; // fully transparent
        var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, px, w * 4);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        string path = Path.Combine(_dir, name);
        using var fs = File.Create(path);
        enc.Save(fs);
        return path;
    }

    [Fact]
    public void ImagesBecomeAPdfAndThePdfCanBeCompressed()
    {
        string a = MakeNoisyJpeg("big1.jpg", 2600, 1800);
        string b = MakeTransparentPng("logo.png");
        string pdf = Path.Combine(_dir, "album.pdf");
        var made = DocumentTools.ImagesToPdf(new[] { a, b }, pdf);
        Assert.True(made.Success, made.Error);

        string small = Path.Combine(_dir, "album_small.pdf");
        var r = DocumentTools.CompressPdf(pdf, small, level: 2);
        Assert.True(r.Success, r.Error);
        Assert.True(new FileInfo(small).Length < new FileInfo(pdf).Length * 0.8,
            $"compressed {new FileInfo(small).Length} vs {new FileInfo(pdf).Length}");

        string merged = Path.Combine(_dir, "merged.pdf");
        Assert.True(DocumentTools.MergePdfs(new[] { pdf, small }, merged).Success);
        using var doc = PdfSharp.Pdf.IO.PdfReader.Open(merged, PdfSharp.Pdf.IO.PdfDocumentOpenMode.Import);
        Assert.Equal(4, doc.PageCount);
    }

    [Fact]
    public void OfficePicturesAreShrunkAndThePackageStaysValid()
    {
        string pic = MakeNoisyJpeg("pic.jpg", 3000, 2000);
        string docx = Path.Combine(_dir, "report.docx");
        using (var zip = ZipFile.Open(docx, ZipArchiveMode.Create))
        {
            var ct = zip.CreateEntry("[Content_Types].xml");
            using (var w = new StreamWriter(ct.Open())) w.Write("<Types/>");
            zip.CreateEntryFromFile(pic, "word/media/image1.jpg", CompressionLevel.NoCompression);
            var doc = zip.CreateEntry("word/document.xml");
            using (var w = new StreamWriter(doc.Open())) w.Write(new string('a', 20000));
        }

        string small = Path.Combine(_dir, "report_small.docx");
        var r = DocumentTools.CompressOffice(docx, small, level: 1);
        Assert.True(r.Success, r.Error);
        Assert.True(new FileInfo(small).Length < new FileInfo(docx).Length * 0.7);
        using var check = ZipFile.OpenRead(small);
        Assert.Equal(new[] { "[Content_Types].xml", "word/media/image1.jpg", "word/document.xml" }, check.Entries.Select(e => e.FullName));
        using var img = check.GetEntry("word/media/image1.jpg")!.Open();
        using var ms = new MemoryStream();
        img.CopyTo(ms);
        ms.Position = 0;
        var frame = BitmapDecoder.Create(ms, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
        Assert.Equal(1600, Math.Max(frame.PixelWidth, frame.PixelHeight));
    }

    [Fact]
    public async Task OtherFilesAreZippedAndArchivesAreLeftAlone()
    {
        string txt = Path.Combine(_dir, "log.txt");
        File.WriteAllText(txt, string.Concat(Enumerable.Repeat("negarkhaneh ", 4000)));
        var result = await new ConverterService().ConvertFilesAsync(new[] { txt }, "compress", compressionOverride: new CompressionSettings());
        Assert.True(result.Success, result.Message);
        Assert.EndsWith("log.zip", result.Outputs.Single());
        Assert.True(new FileInfo(result.Outputs[0]).Length < new FileInfo(txt).Length);
    }

    // ------------------------------------------------------------------ real FFmpeg (skipped when not installed)

    private static string? Ffmpeg => Release312Tests.RequireFfmpeg();

    private static void Run(string ffmpeg, params string[] args)
    {
        var psi = new ProcessStartInfo(ffmpeg) { CreateNoWindow = true, UseShellExecute = false, RedirectStandardError = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        p.StandardError.ReadToEnd();
        p.WaitForExit();
        Assert.Equal(0, p.ExitCode);
    }

    private string MakeVideo(string ffmpeg, string name = "sample.mp4", int seconds = 6)
    {
        string path = Path.Combine(_dir, name);
        Run(ffmpeg, "-hide_banner", "-y", "-f", "lavfi", "-i", "testsrc2=size=640x360:rate=25", "-f", "lavfi", "-i", "sine=frequency=440",
            "-t", seconds.ToString(), "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac", "-shortest", path);
        return path;
    }

    [Fact]
    public async Task FfmpegConversionsProduceRealFiles()
    {
        if (Ffmpeg is not { } ffmpeg) return;
        var converter = new ConverterService();
        var opts = new CompressionSettings();
        string video = MakeVideo(ffmpeg);

        foreach (var action in new[] { "mkv", "mute", "m4a", "jpg", "compress:v480", "rotate", "webm", "opus", "flac", "gif" })
        {
            var r = await converter.ConvertFilesAsync(new[] { video }, action, compressionOverride: opts);
            Assert.True(r.Success, $"{action}: {r.Message}");
            Assert.True(File.Exists(r.Outputs.Single()), action);
        }

        var muted = await FfmpegProbe.ProbeAsync(ffmpeg, Path.Combine(_dir, "sample_muted.mp4"));
        Assert.True(muted.HasVideo);
        Assert.False(muted.HasAudio);

        string png = MakeTransparentPng("clear.png");
        foreach (var action in new[] { "jpg", "webp", "ico", "gray", "resize:half", "avif", "strip" })
        {
            var r = await converter.ConvertFilesAsync(new[] { png }, action, compressionOverride: opts);
            Assert.True(r.Success, $"{action}: {r.Message}");
        }
        // transparent pixels became white, not black
        var jpg = BitmapDecoder.Create(new Uri(Path.Combine(_dir, "clear_converted.jpg")), BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
        var rgb = new FormatConvertedBitmap(jpg, PixelFormats.Bgr24, null, 0);
        var pixel = new byte[3];
        rgb.CopyPixels(new System.Windows.Int32Rect(10, 10, 1, 1), pixel, 3, 0);
        Assert.True(pixel.All(c => c > 240), $"pixel {string.Join(",", pixel)}");
    }

    [Fact]
    public async Task TrimKeepsOrRemovesTheSelection()
    {
        if (Ffmpeg is not { } ffmpeg) return;
        string video = MakeVideo(ffmpeg, "long.mp4", seconds: 10);
        var streams = await FfmpegProbe.ProbeAsync(ffmpeg, video);

        var keep = await ConverterService.TrimAsync(video, new TrimRequest(2, 6, Precise: true), streams, null, default);
        Assert.True(keep.Success, keep.Message);
        Assert.InRange((await FfmpegProbe.ProbeAsync(ffmpeg, keep.Outputs[0])).DurationSeconds, 3.8, 4.3);

        var cut = await ConverterService.TrimAsync(video, new TrimRequest(2, 6, Precise: true, RemoveSelection: true, FadeAudio: false), streams, null, default);
        Assert.True(cut.Success, cut.Message);
        Assert.InRange((await FfmpegProbe.ProbeAsync(ffmpeg, cut.Outputs[0])).DurationSeconds, 5.7, 6.3);

        var fast = await ConverterService.TrimAsync(video, new TrimRequest(0, 5, Precise: false), streams, null, default);
        Assert.True(fast.Success, fast.Message);

        string mp3 = Path.Combine(_dir, "voice.mp3");
        Run(ffmpeg, "-hide_banner", "-y", "-f", "lavfi", "-i", "sine=frequency=300", "-t", "8", "-c:a", "libmp3lame", mp3);
        var audioStreams = await FfmpegProbe.ProbeAsync(ffmpeg, mp3);
        var fade = await ConverterService.TrimAsync(mp3, new TrimRequest(1, 5, Precise: true, FadeAudio: true), audioStreams, null, default);
        Assert.True(fade.Success, fade.Message);
        Assert.EndsWith(".mp3", fade.Outputs[0]);
    }

    [Fact]
    public async Task CompressionNeverReturnsABiggerFile()
    {
        if (Ffmpeg is not { } ffmpeg) return;
        // A tiny, already efficient JPEG: re-encoding at high quality would grow it.
        string tiny = Path.Combine(_dir, "tiny.jpg");
        Run(ffmpeg, "-hide_banner", "-y", "-f", "lavfi", "-i", "color=c=gray:s=32x32", "-frames:v", "1", "-q:v", "31", tiny);
        var r = await new ConverterService().ConvertFilesAsync(new[] { tiny }, "compress:keep",
            compressionOverride: new CompressionSettings { QualityPercent = 95, ResolutionMode = 0 });
        Assert.True(r.Success, r.Message);
        Assert.Empty(r.Outputs);
        Assert.False(File.Exists(Path.Combine(_dir, "tiny_small.jpg")));
    }
}
