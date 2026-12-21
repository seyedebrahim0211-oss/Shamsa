using System.Diagnostics;
using System.IO;
using System.Text;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using Shamsa.Services;
using Shamsa.Views;
using Xunit;

namespace Shamsa.Tests;

/// <summary>3.12: PDF page tools, subtitles, social/custom presets, watermark/join builders, updater, job queue.</summary>
[Collection("MediaSettings")]
public class Release312Tests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "negar-312-tests-" + Guid.NewGuid().ToString("N"));

    public Release312Tests() => Directory.CreateDirectory(_dir);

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

    /// <summary>PDF whose page widths are 101, 102 … points, so the page order can be read back.</summary>
    private string MakePdf(string name, int pages)
    {
        string path = Path.Combine(_dir, name);
        using var doc = new PdfDocument();
        for (int i = 1; i <= pages; i++)
        {
            var page = doc.AddPage();
            page.Width = PdfSharp.Drawing.XUnit.FromPoint(100 + i);
            page.Height = PdfSharp.Drawing.XUnit.FromPoint(300);
        }
        doc.Save(path);
        return path;
    }

    private static int[] PageMarks(string path, string? password = null)
    {
        using var doc = password == null
            ? PdfReader.Open(path, PdfDocumentOpenMode.Import)
            : PdfReader.Open(path, password, PdfDocumentOpenMode.Import);
        return doc.Pages.Cast<PdfPage>().Select(p => (int)Math.Round(p.Width.Point) - 100).ToArray();
    }

    // ------------------------------------------------------------------ PDF tools

    [Fact]
    public void PageSpecsAcceptRangesReverseAndPersianDigits()
    {
        Assert.Equal(new[] { 1, 2, 3, 7 }, DocumentTools.ParsePageSpec("1-3, 7", 10));
        Assert.Equal(new[] { 3, 1, 2 }, DocumentTools.ParsePageSpec("3 1 2", 3));
        Assert.Equal(new[] { 5, 4, 3 }, DocumentTools.ParsePageSpec("5-3", 5));
        Assert.Equal(new[] { 2, 1 }, DocumentTools.ParsePageSpec("۲،۱", 4));
        Assert.Equal(new[] { 8, 9, 10 }, DocumentTools.ParsePageSpec("8-", 10));
        Assert.Equal(new[] { 1, 2 }, DocumentTools.ParsePageSpec("-2", 10));
        Assert.Throws<ArgumentOutOfRangeException>(() => DocumentTools.ParsePageSpec("1-12", 10));
        Assert.Throws<ArgumentOutOfRangeException>(() => DocumentTools.ParsePageSpec("0", 10));
        Assert.Throws<FormatException>(() => DocumentTools.ParsePageSpec("abc", 10));
        Assert.Throws<FormatException>(() => DocumentTools.ParsePageSpec(" , ", 10));
    }

    [Fact]
    public void PdfSplitRotateAndExtractKeepPages()
    {
        string pdf = MakePdf("doc.pdf", 4);

        string splitDir = Path.Combine(_dir, "doc_split");
        var split = DocumentTools.SplitPdf(pdf, splitDir);
        Assert.True(split.Success, split.Error);
        var parts = Directory.GetFiles(splitDir, "*.pdf").OrderBy(f => f).ToArray();
        Assert.Equal(new[] { "doc-01.pdf", "doc-02.pdf", "doc-03.pdf", "doc-04.pdf" }, parts.Select(Path.GetFileName));
        Assert.Equal(new[] { 3 }, PageMarks(parts[2]));

        string rotated = Path.Combine(_dir, "doc_rotated.pdf");
        Assert.True(DocumentTools.RotatePdf(pdf, rotated, 90).Success);
        using (var r = PdfReader.Open(rotated, PdfDocumentOpenMode.Import))
            Assert.All(r.Pages.Cast<PdfPage>(), p => Assert.Equal(90, p.Rotate));

        string picked = Path.Combine(_dir, "doc_selected.pdf");
        var extract = DocumentTools.ExtractPages(pdf, picked, "4, 1-2, 2");
        Assert.True(extract.Success, extract.Error);
        Assert.Equal(new[] { 4, 1, 2, 2 }, PageMarks(picked));

        var bad = DocumentTools.ExtractPages(pdf, Path.Combine(_dir, "bad.pdf"), "9");
        Assert.False(bad.Success);
        Assert.Contains("9", bad.Error);
    }

    [Fact]
    public void PdfLockNeedsThePasswordAndUnlockRemovesIt()
    {
        string pdf = MakePdf("secret.pdf", 2);
        string locked = Path.Combine(_dir, "secret_locked.pdf");
        var ascii = DocumentTools.ProtectPdf(pdf, Path.Combine(_dir, "ascii.pdf"), "pass-1234");
        Assert.True(ascii.Success, "ascii: " + ascii.Error);
        var persian = DocumentTools.ProtectPdf(pdf, Path.Combine(_dir, "fa.pdf"), "رمز");
        Assert.False(persian.Success);
        Assert.Equal(DocumentTools.NonAsciiPasswordMessage, persian.Error);
        // Persian digits typed on a Persian keyboard are the same password as ASCII digits
        var protect = DocumentTools.ProtectPdf(pdf, locked, "key-۱۲۳۴");
        Assert.True(protect.Success, protect.Error);
        Assert.False(DocumentTools.ProtectPdf(pdf, Path.Combine(_dir, "x.pdf"), "").Success);

        Assert.ThrowsAny<Exception>(() => PageMarks(locked));
        Assert.Equal(new[] { 1, 2 }, PageMarks(locked, "key-1234"));

        Assert.False(DocumentTools.UnlockPdf(locked, Path.Combine(_dir, "wrong.pdf"), "nope").Success);
        string unlocked = Path.Combine(_dir, "secret_unlocked.pdf");
        var ok = DocumentTools.UnlockPdf(locked, unlocked, "key-1234");
        Assert.True(ok.Success, ok.Error);
        Assert.Equal(new[] { 1, 2 }, PageMarks(unlocked));
    }

    [Fact]
    public async Task PdfToolsRunThroughTheConverterWithSecrets()
    {
        string pdf = MakePdf("book.pdf", 3);
        var converter = new ConverterService();

        var missing = await converter.ConvertFilesAsync(new[] { pdf }, "pdflock");
        Assert.False(missing.Success);

        var locked = await converter.ConvertFilesAsync(new[] { pdf }, "pdflock", secret: "pw");
        Assert.True(locked.Success, locked.Message);
        Assert.EndsWith("book_locked.pdf", locked.Outputs.Single());
        Assert.True(File.Exists(pdf), "the original must stay");

        var reordered = await converter.ConvertFilesAsync(new[] { pdf }, "pdfextract", secret: "3-1");
        Assert.True(reordered.Success, reordered.Message);
        Assert.Equal(new[] { 3, 2, 1 }, PageMarks(reordered.Outputs.Single()));

        var split = await converter.ConvertFilesAsync(new[] { pdf }, "pdfsplit");
        Assert.True(split.Success, split.Message);
        Assert.Equal(3, Directory.GetFiles(split.Outputs.Single(), "*.pdf").Length);
    }

    // ------------------------------------------------------------------ subtitles

    [Fact]
    public void SubtitlesInWindows1256AreDecodedAndStyled()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        const string persian = "سلام دنیا";
        // 1256 files spell ی/ک with the Arabic letters; reading must give Persian ones back
        byte[] ansi = Encoding.GetEncoding(1256).GetBytes("1\r\n00:00:01,000 --> 00:00:02,000\r\n" + persian.Replace('\u06CC', '\u064A') + "\r\n");
        Assert.Contains(persian, SubtitleTools.ReadText(ansi));
        Assert.Contains(persian, SubtitleTools.ReadText(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(persian)).ToArray()));
        Assert.Contains(persian, SubtitleTools.ReadText(Encoding.UTF8.GetBytes(persian)));
        Assert.Contains(persian, SubtitleTools.ReadText(Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(persian)).ToArray()));

        string srt = Path.Combine(_dir, "movie.srt");
        File.WriteAllBytes(srt, ansi);
        string work = Path.Combine(_dir, "work");
        Assert.Equal("sub.srt", SubtitleTools.PrepareUtf8Copy(srt, work));
        Assert.Contains(persian, File.ReadAllText(Path.Combine(work, "sub.srt"), Encoding.UTF8));

        string style = SubtitleTools.ForceStyle("box", 22, "#FFCC00");
        Assert.Contains("FontName=Vazirmatn", style);
        Assert.Contains("PrimaryColour=&H0000CCFF", style);
        Assert.Contains("BorderStyle=3", style);
        Assert.Contains("FontSize=30", SubtitleTools.ForceStyle("big", 22, "#FFFFFF"));
        Assert.Contains("Alignment=8", SubtitleTools.ForceStyle("top", 22, "bad"));
    }

    [Fact]
    public void SubtitleIsFoundByNameBesideOrDropped()
    {
        string video = Touch("trip.mp4");
        Assert.Null(SubtitleTools.FindFor(video, new[] { video }, 1));
        Assert.False(ConverterService.IsApplicable(new[] { video }, "subburn"));

        string sidecar = Touch("trip.fa.srt");
        Assert.Equal(sidecar, SubtitleTools.FindFor(video, new[] { video }, 1));
        Assert.True(ConverterService.IsApplicable(new[] { video }, "subburn"));

        string other = Touch("other-name.ass");
        Assert.Equal(other, SubtitleTools.FindFor(video, new[] { video, other }, 1));
        Assert.Equal(DonutSelection.Video, DonutMenuCatalog.Classify(new[] { video, other }));
    }

    // ------------------------------------------------------------------ presets

    [Fact]
    public void SocialPresetsSetShapeAndSize()
    {
        var baseline = new CompressionSettings();
        var story = ConverterService.ApplyPreset(baseline, "igstory");
        Assert.Equal(1, story.AspectMode);
        var post = ConverterService.ApplyPreset(baseline, "igpost");
        Assert.Equal(2, post.AspectMode);
        Assert.Equal(9, post.ResolutionMode);
        Assert.Equal(3, ConverterService.ApplyPreset(baseline, "igsquare").AspectMode);
        Assert.Equal(15, ConverterService.ApplyPreset(baseline, "wa").TargetVideoSizeMb);
        Assert.Equal(0, baseline.AspectMode);

        var (pw, ph) = ConverterService.ComputeTargetDimensions(1920, 1080, FileKind.Video, post);
        Assert.InRange(ph, 1, 1350);
        Assert.InRange(Math.Abs(pw * 5 - ph * 4), 0, 12); // 4:5 frame
        Assert.Equal("crop='trunc(min(iw,ih*9/16)/2)*2':'trunc(min(ih,iw*16/9)/2)*2'", ConverterService.AspectCropFilter(1));
        Assert.Equal(string.Empty, ConverterService.AspectCropFilter(0));
        Assert.Equal(2.0, ConverterService.SpeedOf("2"));
        Assert.Equal(0.5, ConverterService.SpeedOf("0.1"));
    }

    [Fact]
    public void CustomPresetsApplyAndOverflowToTheMoreRing()
    {
        var list = SettingsService.Current.CustomPresets;
        var added = Enumerable.Range(1, 3).Select(i => new CustomPreset
        {
            Id = "t312x" + i, Name = "تست " + i, Kind = 1,
            Settings = new CompressionSettings { QualityPercent = 40 + i, ResolutionMode = 7 }
        }).ToList();
        list.AddRange(added);
        try
        {
            var applied = ConverterService.ApplyPreset(new CompressionSettings(), "u.t312x2");
            Assert.Equal(42, applied.QualityPercent);
            Assert.Equal(7, applied.ResolutionMode);
            Assert.Contains("تست 2", ConverterService.ActionLabel("compress:u.t312x2"));

            string video = Touch("clip.mp4");
            var ring = DonutMenuCatalog.Submenu("compress", new[] { video })!;
            Assert.True(ring.Items.Count <= 8);
            Assert.Equal("compress-more", ring.Items[^1].Submenu);
            var more = DonutMenuCatalog.Submenu("compress-more", new[] { video })!;
            var reachable = ring.Items.Concat(more.Items).Select(i => i.Action).ToList();
            Assert.All(added, p => Assert.Contains("compress:u." + p.Id, reachable));

            // image presets do not show for videos
            string image = Touch("pic.jpg");
            Assert.DoesNotContain(DonutMenuCatalog.Submenu("compress", new[] { image })!.Items, i => i.Action.StartsWith("compress:u.t312x"));
        }
        finally
        {
            foreach (var p in added) list.Remove(p);
        }
    }

    [Fact]
    public void PresetFilesRoundTripWithValidation()
    {
        var p = new CustomPreset { Id = "dup1", Name = "واتس‌اپ کوچک", Icon = "💬", Kind = 1, Settings = new CompressionSettings { QualityPercent = 55, TargetVideoSizeMb = 12 } };
        string json = PresetFile.Serialize(new[] { p });
        var back = Assert.Single(PresetFile.Deserialize(json, new[] { "DUP1" }));
        Assert.NotEqual("dup1", back.Id);
        Assert.Equal(p.Name, back.Name);
        Assert.Equal(12, back.Settings.TargetVideoSizeMb);

        string hostile = json.Replace("\"QualityPercent\": 55", "\"QualityPercent\": 999").Replace("\"Kind\": 1", "\"Kind\": 42");
        var clamped = Assert.Single(PresetFile.Deserialize(hostile, Array.Empty<string>()));
        Assert.Equal(95, clamped.Settings.QualityPercent);
        Assert.Equal(3, clamped.Kind);
        Assert.Equal("dup1", clamped.Id);

        Assert.ThrowsAny<Exception>(() => PresetFile.Deserialize("{\"Version\":1,\"Presets\":[]}", Array.Empty<string>()));
        Assert.ThrowsAny<Exception>(() => PresetFile.Deserialize("not json", Array.Empty<string>()));
    }

    // ------------------------------------------------------------------ menus

    [Fact]
    public void RadialMenuOffersTheNewTools()
    {
        string a = Touch("a.mp4"), b = Touch("b.mp4");
        var primary = DonutMenuCatalog.Primary(new[] { a }).Items.Select(i => i.IsSubmenu ? "sub:" + i.Submenu : i.Action).ToList();
        Assert.Contains("sub:share", primary);
        Assert.Contains("trim", primary);
        Assert.True(primary.Count <= 8);

        var single = DonutMenuCatalog.Tools(new[] { a }).Items.Select(i => i.IsSubmenu ? "sub:" + i.Submenu : i.Action).ToList();
        Assert.DoesNotContain("join", single);
        Assert.Contains("sub:crop", single);
        Assert.Contains("watermark", single);
        Assert.Contains("join", DonutMenuCatalog.Tools(new[] { a, b }).Items.Select(i => i.Action));

        string pdf = MakePdf("p.pdf", 2);
        var pdfFace = DonutMenuCatalog.Primary(new[] { pdf }).Items.Select(i => i.IsSubmenu ? "sub:" + i.Submenu : i.Action).ToList();
        Assert.Contains("ocr", pdfFace);
        Assert.Contains("sub:pdfpages", pdfFace);
        var pages = DonutMenuCatalog.Submenu("pdfpages", new[] { pdf })!.Items.Select(i => i.Action).ToList();
        Assert.Contains("pdfsplit", pages);
        Assert.Contains("pdflock", pages);
        Assert.Contains("pdfunlock", pages);

        var share = DonutMenuCatalog.Submenu("share", new[] { a })!.Items.Select(i => i.Action).ToList();
        Assert.Contains("compress:tg", share);
        Assert.Contains("compress:igstory", share);

        Assert.True(MediaActions.IsKnownAction("compress:v720"));
        Assert.True(MediaActions.IsKnownAction("subburn:big"));
        Assert.False(MediaActions.IsKnownAction("format-c"));
    }

    // ------------------------------------------------------------------ FFmpeg argument builders

    [Fact]
    public void WatermarkSubtitleAndJoinArgumentsUseRelativeFiles()
    {
        var wm = new ConverterService.WatermarkSpec(null, "wm.txt", "font.ttf", 3, 80, 16);
        var args = ConverterService.BuildWatermarkArguments(@"C:\in put\a.mp4", @"C:\out\a_wm.mp4", wm, 1920, isVideo: true);
        string graph = args[args.IndexOf("-filter_complex") + 1];
        Assert.Contains("drawtext=fontfile=font.ttf:textfile=wm.txt", graph);
        Assert.DoesNotContain(@"C:\", graph);
        Assert.Contains("0:a?", args);

        // Free (mouse-placed) position: fractions inside the safe margin, custom colour, no shadow.
        var custom = new ConverterService.WatermarkSpec(null, "wm.txt", "font.ttf", ConverterService.WatermarkCustomPosition, 80, 16,
            TextX: 0.25, TextY: 0.5, TextColorHex: "#E5B85B", Shadow: false);
        string cg = string.Join(" ", ConverterService.BuildWatermarkArguments("a.mp4", "b.mp4", custom, 1920, isVideo: true));
        Assert.Contains("x=58+(w-tw-2*58)*0.25", cg);
        Assert.Contains("y=58+(h-th-2*58)*0.5", cg);
        Assert.Contains("fontcolor=0xE5B85B@0.8", cg);
        Assert.DoesNotContain("shadowcolor", cg);
        Assert.False(ConverterService.IsHexColor("red;x"));

        var burn = ConverterService.BuildSubtitleArguments("a.mp4", "a_sub.mp4", "sub.srt", burn: true, SubtitleTools.ForceStyle("std", 22, "#FFFFFF"));
        Assert.Contains(burn, x => x.StartsWith("subtitles=sub.srt:fontsdir=fonts:force_style='FontName=Vazirmatn"));
        var softMp4 = ConverterService.BuildSubtitleArguments("a.mp4", "a_sub.mp4", "sub.srt", burn: false, "");
        Assert.Contains("mov_text", softMp4);
        Assert.Contains("language=per", softMp4);
        var softMkv = ConverterService.BuildSubtitleArguments("a.mkv", "a_sub.mkv", "sub.srt", burn: false, "");
        Assert.Equal("copy", softMkv[softMkv.IndexOf("-c") + 1]);

        var same = new MediaStreams(5, "h264", "aac", 1280, 720);
        var copy = ConverterService.BuildJoinArguments(new[] { ("a.mp4", same), ("b.mp4", same) }, "j.mp4", "list.txt");
        Assert.Contains("concat", copy);
        Assert.Contains("list.txt", copy);
        Assert.Equal("copy", copy[copy.IndexOf("-c") + 1]);

        var mixed = ConverterService.BuildJoinArguments(new[] { ("a.mp4", same), ("b.mov", new MediaStreams(3, "hevc", null, 1080, 1920)) }, "j.mp4", "list.txt");
        string mixGraph = mixed[mixed.IndexOf("-filter_complex") + 1];
        Assert.Contains("concat=n=2:v=1:a=1", mixGraph);
        Assert.Contains("pad=1280:720", mixGraph);
        Assert.Contains(mixed, x => x.StartsWith("anullsrc"));

        Assert.Equal("file 'C:\\v\\it'\\''s.mp4'\nfile 'b.mp4'\n", ConverterService.BuildConcatList(new[] { @"C:\v\it's.mp4", "b.mp4" }));

        var nv = HardwareEncoders.Args("hevc_nvenc", 23, 0);
        Assert.Contains("-cq", nv);
        Assert.Contains("hvc1", nv);
        Assert.Contains("-global_quality", HardwareEncoders.Args("h264_qsv", 23, 0));
        Assert.Contains("-qp_p", HardwareEncoders.Args("h264_amf", 23, 0));
        Assert.Contains("2000k", HardwareEncoders.Args("h264_nvenc", 23, 2000));
    }

    // ------------------------------------------------------------------ updater

    private static UpdateInfo Release(string? small = "Shamsa-Update-v9.0.0-win-x64.exe", string? ffmpeg = "9.1") =>
        new(new Version(9, 0, 0), "v9.0.0", "Shamsa-Setup-v9.0.0-win-x64.exe", new Uri("https://example.invalid/setup.exe"),
            new Uri("https://example.invalid/SHA256SUMS.txt"), "https://example.invalid", 200_000_000, "", DateTime.UtcNow,
            small, small == null ? null : new Uri("https://example.invalid/small.exe"), small == null ? 0 : 40_000_000, ffmpeg);

    [Fact]
    public void SmallUpdateIsUsedOnlyWithTheSameFfmpeg()
    {
        Assert.Equal("Shamsa-Update-v9.0.0-win-x64.exe", UpdateService.ChooseAsset(Release(), "9.1").Name);
        Assert.Equal("Shamsa-Setup-v9.0.0-win-x64.exe", UpdateService.ChooseAsset(Release(), "8.0").Name);
        Assert.Equal("Shamsa-Setup-v9.0.0-win-x64.exe", UpdateService.ChooseAsset(Release(), null).Name);
        Assert.Equal("Shamsa-Setup-v9.0.0-win-x64.exe", UpdateService.ChooseAsset(Release(small: null), "9.1").Name);
        Assert.Equal("Shamsa-Setup-v9.0.0-win-x64.exe", UpdateService.ChooseAsset(Release(ffmpeg: null), "9.1").Name);
    }

    [Fact]
    public void ManifestAndChecksumsRejectTampering()
    {
        string json = """
            {"tag":"v3.12.0","published":"2026-12-05T10:00:00Z","ffmpeg":"9.1","notes":"یادداشت",
             "files":[{"name":"Shamsa-Setup-v3.12.0-win-x64.exe","size":10},{"name":"..\\evil.exe","size":1},
                      {"name":"sub/x.exe","size":1},{"name":"C:x.exe","size":1}]}
            """;
        var m = UpdateService.ReadManifest(json);
        Assert.Equal("v3.12.0", m.Tag);
        Assert.Equal("9.1", m.Ffmpeg);
        Assert.Equal("Shamsa-Setup-v3.12.0-win-x64.exe", Assert.Single(m.Files).Name);
        Assert.Throws<InvalidDataException>(() => UpdateService.ReadManifest("{\"tag\":\"v3.12.0/../x\"}"));

        string hash = new string('a', 64);
        string sums = $"{hash} *Shamsa-Update-v3.12.0-win-x64.exe\n{new string('b', 64)}  update.json\nbroken line\n";
        Assert.Equal(hash, UpdateService.ParseChecksum(sums, "Shamsa-Update-v3.12.0-win-x64.exe"));
        Assert.Equal(new string('b', 64), UpdateService.ParseChecksum(sums, "update.json"));
        Assert.Null(UpdateService.ParseChecksum(sums, "Shamsa-Setup-v3.12.0-win-x64.exe"));

        Assert.True(UpdateService.IsValidMirror("https://mirror.example.ir/negar"));
        Assert.False(UpdateService.IsValidMirror("http://mirror.example.ir/negar"));
        Assert.False(UpdateService.IsValidMirror("https://user:pw@mirror.example.ir"));
        Assert.False(UpdateService.IsValidMirror("https://mirror.example.ir/?a=1"));
        Assert.False(UpdateService.IsValidMirror("not a url"));
    }

    [Fact]
    public void SignaturePolicyFollowsTheInstalledBuild()
    {
        var unsigned = new SignatureCheck.Result(false, false, null);
        var signed = new SignatureCheck.Result(true, true, "CN=Negarkhaneh");
        Assert.Null(SignatureCheck.UpdatePolicy(unsigned, unsigned));
        Assert.Null(SignatureCheck.UpdatePolicy(signed, signed));
        Assert.NotNull(SignatureCheck.UpdatePolicy(signed, unsigned));
        Assert.NotNull(SignatureCheck.UpdatePolicy(signed, new SignatureCheck.Result(true, false, "CN=Negarkhaneh")));
        Assert.NotNull(SignatureCheck.UpdatePolicy(signed, new SignatureCheck.Result(true, true, "CN=Someone Else")));

        Assert.False(SignatureCheck.Check(Touch("plain.exe", 2048)).IsSigned);
        Assert.False(SignatureCheck.Check(Path.Combine(_dir, "missing.exe")).IsSigned);
    }

    // ------------------------------------------------------------------ job queue

    [Fact]
    public async Task QueueRunsJobsAndRetriesFailures()
    {
        string txt = Path.Combine(_dir, "notes.txt");
        File.WriteAllText(txt, string.Concat(Enumerable.Repeat("negar ", 3000)));
        var ok = JobQueue.Enqueue("zip", new[] { txt });
        var done = await ok.Completion.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.True(done.Success, done.Message);
        Assert.Equal(JobState.Done, ok.State);
        Assert.False(ok.CanRetry);
        Assert.Null(JobQueue.Retry(ok));

        string pdf = MakePdf("locked-src.pdf", 1);
        string locked = Path.Combine(_dir, "locked.pdf");
        Assert.True(DocumentTools.ProtectPdf(pdf, locked, "right").Success);
        var bad = JobQueue.Enqueue("pdfunlock", new[] { locked }, "wrong");
        await bad.Completion.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(JobState.Failed, bad.State);
        Assert.True(bad.CanRetry);
        var again = JobQueue.Retry(bad);
        Assert.NotNull(again);
        Assert.Equal(new[] { locked }, again!.Files);
        await again.Completion.WaitAsync(TimeSpan.FromSeconds(30));

        JobQueue.ClearFinished();
        Assert.DoesNotContain(JobQueue.Jobs, j => j == ok);
    }

    // ------------------------------------------------------------------ real FFmpeg (CI sets NEGAR_REQUIRE_FFMPEG)

    internal static string? RequireFfmpeg()
    {
        string? path = FfmpegManager.GetFfmpegPath(refresh: true);
        if (path == null && Environment.GetEnvironmentVariable("NEGAR_REQUIRE_FFMPEG") == "1")
            throw new InvalidOperationException("FFmpeg is required for this test run but was not found.");
        return path;
    }

    private static string Run(string ffmpeg, bool mustSucceed, params string[] args)
    {
        var psi = new ProcessStartInfo(ffmpeg) { CreateNoWindow = true, UseShellExecute = false, RedirectStandardError = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        string err = p.StandardError.ReadToEnd();
        p.WaitForExit();
        if (mustSucceed) Assert.True(p.ExitCode == 0, err);
        return err;
    }

    private string MakeVideo(string ffmpeg, string name, int seconds, string size = "640x360")
    {
        string path = Path.Combine(_dir, name);
        Run(ffmpeg, true, "-hide_banner", "-y", "-f", "lavfi", "-i", $"testsrc2=size={size}:rate=25", "-f", "lavfi", "-i", "sine=frequency=440",
            "-t", seconds.ToString(), "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac", "-shortest", path);
        return path;
    }

    [Fact]
    public async Task FfmpegCropSpeedAndJoin()
    {
        if (RequireFfmpeg() is not { } ffmpeg) return;
        var converter = new ConverterService();
        string video = MakeVideo(ffmpeg, "base.mp4", 4);

        var crop = await converter.ConvertFilesAsync(new[] { video }, "crop:916");
        Assert.True(crop.Success, crop.Message);
        var cropped = await FfmpegProbe.ProbeAsync(ffmpeg, crop.Outputs.Single());
        Assert.Equal(360, cropped.Height);
        Assert.InRange(cropped.Width, 200, 204);

        var fast = await converter.ConvertFilesAsync(new[] { video }, "speed:2");
        Assert.True(fast.Success, fast.Message);
        Assert.InRange((await FfmpegProbe.ProbeAsync(ffmpeg, fast.Outputs.Single())).DurationSeconds, 1.7, 2.4);

        string second = MakeVideo(ffmpeg, "second.mp4", 3);
        var joined = await converter.ConvertFilesAsync(new[] { video, second }, "join");
        Assert.True(joined.Success, joined.Message);
        Assert.InRange((await FfmpegProbe.ProbeAsync(ffmpeg, joined.Outputs.Single())).DurationSeconds, 6.5, 7.6);

        string portrait = MakeVideo(ffmpeg, "portrait.mp4", 2, "360x640");
        var mixed = await converter.ConvertFilesAsync(new[] { video, portrait }, "join");
        Assert.True(mixed.Success, mixed.Message);
        var m = await FfmpegProbe.ProbeAsync(ffmpeg, mixed.Outputs.Single());
        Assert.Equal((640, 360), (m.Width, m.Height));
        Assert.InRange(m.DurationSeconds, 5.5, 6.6);
    }

    [Fact]
    public async Task FfmpegWatermarkAndPersianSubtitles()
    {
        if (RequireFfmpeg() is not { } ffmpeg) return;
        var converter = new ConverterService();
        string video = MakeVideo(ffmpeg, "film.mp4", 3);

        var s = SettingsService.Current;
        var (text, image) = (s.WatermarkText, s.WatermarkImagePath);
        s.WatermarkText = "نگارخانه ۱۴۰۵";
        s.WatermarkImagePath = string.Empty;
        try
        {
            var wm = await converter.ConvertFilesAsync(new[] { video }, "watermark");
            Assert.True(wm.Success, wm.Message);
            var probe = await FfmpegProbe.ProbeAsync(ffmpeg, wm.Outputs.Single());
            Assert.Equal((640, 360), (probe.Width, probe.Height));
            Assert.True(probe.HasAudio);
        }
        finally
        {
            s.WatermarkText = text;
            s.WatermarkImagePath = image;
        }

        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        string srt = Path.Combine(_dir, "film.srt");
        File.WriteAllBytes(srt, Encoding.GetEncoding(1256).GetBytes("1\r\n00:00:00,200 --> 00:00:02,500\r\nسلام، اين يک زيرنويس فارسی است\r\n"));

        var burn = await converter.ConvertFilesAsync(new[] { video, srt }, "subburn:box");
        Assert.True(burn.Success, burn.Message);
        Assert.True((await FfmpegProbe.ProbeAsync(ffmpeg, burn.Outputs.Single())).HasVideo);

        var soft = await converter.ConvertFilesAsync(new[] { video }, "subsoft");
        Assert.True(soft.Success, soft.Message);
        string info = Run(ffmpeg, false, "-hide_banner", "-i", soft.Outputs.Single());
        Assert.Contains("Subtitle: mov_text", info);
        Assert.True(File.Exists(video) && File.Exists(srt), "originals must stay");
    }
}

[CollectionDefinition("MediaSettings")]
public class MediaSettingsCollection { }
