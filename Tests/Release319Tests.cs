using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Shamsa.Services;
using Shamsa.Services.Transfer;
using Shamsa.Views;
using Xunit;
using Xunit.Abstractions;

namespace Shamsa.Tests;

[Collection("Hub UI")]
public class Release319Tests(ITestOutputHelper log)
{
    private static readonly string? Ffmpeg = Environment.GetEnvironmentVariable("NEGAR_FFMPEG") is { Length: > 0 } f && File.Exists(f) ? f : FfmpegManager.GetFfmpegPath();
    private const long Eitaa = 20_000_000;

    private static MediaMeta Meta(double minutes, long mb, int w = 1920, int h = 1080) => new(w, h, minutes * 60, mb << 20);

    // ---------------------------------------------------------------- Eitaa

    [Theory]
    [InlineData(0.5)] [InlineData(3)] [InlineData(12)] [InlineData(45)]
    public void EitaaVideosArePlannedBelowTwentyMegabytes(double minutes)
    {
        var o = ConverterService.ApplyPreset(new CompressionSettings { VideoCodec = 1 }, "eitaa");
        Assert.Equal(0, o.VideoCodec); // plays everywhere
        var plan = ConverterService.PlanVideo(o, Meta(minutes, 900), new MediaStreams(minutes * 60, "h264", "aac", 1920, 1080) { Fps = 30 });
        double bytes = (plan.VideoKbps + plan.AudioKbps) * 1000.0 / 8 * minutes * 60;
        Assert.InRange(bytes, minutes < 1 ? 1 : 15_500_000, Eitaa);
        Assert.Equal(0, ConverterService.PlanVideo(o, Meta(minutes, 12), null).VideoKbps); // already small enough: by quality
    }

    [Fact]
    public void SmoothVideoGivesUpFramesBeforeSharpness()
    {
        var o = ConverterService.ApplyPreset(new CompressionSettings(), "eitaa");
        MediaStreams At(double fps) => new(240, "h264", "aac", 1280, 720) { Fps = fps };
        var fast = ConverterService.PlanVideo(o, Meta(4, 300, 1280, 720), At(60));
        var normal = ConverterService.PlanVideo(o, Meta(4, 300, 1280, 720), At(30));
        Assert.True(fast.HalfRate);
        Assert.False(normal.HalfRate);
        Assert.Equal(normal.MaxSide, fast.MaxSide);
        Assert.Contains(ConverterService.BuildArguments("compress", "a.mp4", "b.mp4", o, Meta(4, 300, 1280, 720), At(60)), a => a.StartsWith("fps=30,"));
        Assert.False(ConverterService.PlanVideo(o, Meta(0.2, 300, 1280, 720), At(60)).HalfRate); // enough room for every frame
        Assert.Equal(59.94, FfmpegProbe.Parse("  Stream #0:0(und): Video: h264 (High), yuv420p, 1920x1080, 8000 kb/s, 59.94 fps, 59.94 tbr").Fps);
    }

    [Fact]
    public void LongRecordingsGetABitrateThatFits()
    {
        var o = ConverterService.ApplyPreset(new CompressionSettings(), "eitaa");
        Assert.Equal(128, o.AudioKbpsFor(5 * 60));
        int hour = o.AudioKbpsFor(60 * 60);
        Assert.InRange(hour, 38, 43);
        Assert.True(hour * 1000L / 8 * 3600 < Eitaa);
        Assert.Contains($"{hour}k", ConverterService.BuildArguments("compress", "a.wav", "a.mp3", o, new MediaMeta(0, 0, 3600, 600 << 20)));
        // The limit of the general settings is for video only.
        Assert.Equal(128, new CompressionSettings { TargetVideoSizeMb = 10, AudioKbps = 128 }.AudioKbpsFor(3600));
        Assert.NotEqual(CompressionEstimator.Key("a.mp3", o), CompressionEstimator.Key("a.mp3", new Func<CompressionSettings>(() => { var c = o.Clone(); c.LimitAudio = false; return c; })()));
    }

    [Theory]
    [InlineData(0, "-pass")] [InlineData(1, "-x265-params")]
    public void ASizeLimitIsEncodedInTwoPasses(int codec, string option)
    {
        var o = new CompressionSettings { TargetVideoSizeMb = 19, VideoCodec = codec, HardwareEncoder = codec == 0 ? "h264_nvenc" : "hevc_nvenc" };
        var args = ConverterService.BuildArguments("compress", @"C:\in\a.mp4", @"C:\out\b.mp4", o, Meta(5, 300));
        var (first, second) = ConverterService.TwoPass(args)!.Value;
        Assert.DoesNotContain("-c:a", first);
        Assert.DoesNotContain("0:a?", first);
        Assert.Equal(new[] { "-an", "-f", "null", "NUL" }, first.TakeLast(4));
        Assert.Equal(@"C:\out\b.mp4", second[^1]);
        Assert.Contains("-c:a", second);
        Assert.Contains(option, first);
        Assert.Contains(option, second);
        // by quality, or too long for the CPU: one run
        Assert.Null(ConverterService.TwoPass(ConverterService.BuildArguments("compress", "a.mp4", "b.mp4", new CompressionSettings(), Meta(5, 300))));
        Assert.Contains(ConverterService.BuildArguments("compress", "a.mp4", "b.mp4", o, Meta(90, 3000)), a => a.EndsWith("_nvenc"));
    }

    [Fact]
    public void EitaaIsOfferedWhereverPresetsAre()
    {
        string dir = Directory.CreateTempSubdirectory().FullName;
        try
        {
            foreach (var (name, menu) in new[] { ("a.mp4", "compress"), ("a.mp4", "share"), ("a.jpg", "share"), ("a.mp3", "compress") })
            {
                string file = Path.Combine(dir, name);
                File.WriteAllText(file, "x");
                var ring = DonutMenuCatalog.Submenu(menu, new[] { file })!.Items;
                Assert.Contains("compress:eitaa", ring.Select(i => i.Action));
                Assert.True(ring.Count <= DonutMenuCatalog.MaxSlices);
            }
        }
        finally { Directory.Delete(dir, true); }
        Assert.Contains(ExplorerMenu.EntriesFor(".mp4"), e => e.Arguments.Contains("compress:eitaa"));
        Assert.True(MediaActions.IsKnownAction("compress:eitaa"));
        Assert.Contains("ایتا", ConverterService.ActionLabel("compress:eitaa"));
    }

    /// <summary>Real encodes: the limit holds with both codecs and two passes are at least as close to the original as one.</summary>
    [Theory]
    [InlineData(0)] [InlineData(1)]
    public async Task TwoPassesKeepTheLimitAndTheQuality(int codec)
    {
        if (Ffmpeg == null) { log.WriteLine("FFmpeg is not installed: not measured"); return; }
        string dir = Directory.CreateTempSubdirectory().FullName, file = Path.Combine(dir, "ویدیوی من.mp4");
        try
        {
            // calm, then busy, then calm: exactly what a single pass misjudges
            var made = await ConverterService.RunFfmpegAsync(Ffmpeg, new List<string> { "-y", "-nostdin",
                "-f", "lavfi", "-i", "smptebars=s=640x360:r=25:d=8", "-f", "lavfi", "-i", "testsrc2=s=640x360:r=25:d=6,noise=alls=24:allf=t", "-f", "lavfi", "-i", "mandelbrot=s=640x360:r=25,trim=duration=6",
                "-f", "lavfi", "-i", "sine=f=300:d=20", "-filter_complex", "[0:v]setsar=1,format=yuv420p[a];[1:v]setsar=1,format=yuv420p[b];[2:v]setsar=1,format=yuv420p[c];[a][b][c]concat=n=3:v=1:a=0[v]",
                "-map", "[v]", "-map", "3:a", "-c:v", "libx264", "-preset", "ultrafast", "-crf", "16", file }, null, default);
            Assert.True(made.Ok, made.Error);
            var o = new CompressionSettings { TargetVideoSizeMb = 1, ResolutionMode = 0, VideoCodec = codec };
            var progress = new List<double>();
            var r = await new ConverterService().ConvertFilesAsync(new[] { file }, "compress", new Direct(p => { lock (progress) progress.Add(p.Fraction); }), compressionOverride: o);
            Assert.True(r.Success, r.Message);
            string two = Assert.Single(r.Outputs), one = Path.Combine(dir, "one.mp4");
            long size = new FileInfo(two).Length;
            Assert.InRange(size, 800_000, 1 << 20);
            Assert.DoesNotContain("⚠", r.Message);
            Assert.Contains(progress, p => p is > 0.02 and < 0.36);

            var streams = await FfmpegProbe.ProbeAsync(Ffmpeg, file);
            var single = await ConverterService.RunFfmpegAsync(Ffmpeg, ConverterService.BuildArguments("compress", file, one, o, MediaProbeService.GetMediaMeta(file) with { DurationSeconds = streams.DurationSeconds }, streams), null, default);
            Assert.True(single.Ok, single.Error);
            double a = await SsimAsync(file, two), b = await SsimAsync(file, one);
            log.WriteLine($"codec {codec}: two passes {size:N0} bytes SSIM {a:0.0000}, one pass {new FileInfo(one).Length:N0} bytes SSIM {b:0.0000}");
            Assert.True(a > b - 0.01, $"{a} < {b}");
            Assert.Empty(Directory.GetFiles(dir, "*.log*"));
        }
        finally { Directory.Delete(dir, true); }
    }

    private sealed class Direct(Action<ConversionProgress> to) : IProgress<ConversionProgress> { public void Report(ConversionProgress value) => to(value); }

    private static async Task<double> SsimAsync(string original, string result)
    {
        var psi = new System.Diagnostics.ProcessStartInfo(Ffmpeg!) { RedirectStandardError = true, CreateNoWindow = true, UseShellExecute = false };
        foreach (var a in new[] { "-nostdin", "-i", result, "-i", original, "-lavfi", "[0:v]scale=640:360[x];[x][1:v]ssim", "-an", "-f", "null", "-" }) psi.ArgumentList.Add(a);
        using var p = System.Diagnostics.Process.Start(psi)!;
        string text = await p.StandardError.ReadToEndAsync();
        await p.WaitForExitAsync();
        return double.Parse(System.Text.RegularExpressions.Regex.Match(text, @"All:([0-9.]+)").Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
    }

    // ---------------------------------------------------------------- receiving

    private static void InTempData(Action test)
    {
        string temp = Directory.CreateTempSubdirectory().FullName, original = AppPaths.DataDir;
        AppPaths.DataDir = temp;
        TransferSettings.Reload();
        try { test(); }
        finally { AppPaths.DataDir = original; TransferSettings.Reload(); Directory.Delete(temp, true); }
    }

    private static TransferSession Session(int files, int arrived) => new()
    {
        Incoming = true, PeerAlias = "گوشی", PeerAddress = IPAddress.Loopback,
        Items = Enumerable.Range(0, files).Select(i => new TransferItem { Id = i.ToString(), Name = $"{i}.jpg", Size = 10, Path = $@"C:\x\{i}.jpg", State = i < arrived ? TransferState.Done : TransferState.Failed }).ToList()
    };

    [Fact]
    public void WhatArrivedIsRememberedEvenWhenTheRestFailed() => InTempData(() =>
    {
        int changed = 0;
        void Count() => changed++;
        ReceiveHistory.Changed += Count;
        try
        {
            Assert.Empty(ReceiveHistory.All);
            ReceiveHistory.Add(Session(3, 0));
            Assert.Equal(0, changed);
            ReceiveHistory.Add(Session(3, 2));
            Assert.Equal(new[] { "0.jpg", "1.jpg" }, ReceiveHistory.All.Select(f => Path.GetFileName(f.Path)));
            ReceiveHistory.Add(Session(200, 200));
            Assert.Equal(ReceiveHistory.Max, ReceiveHistory.All.Count);
            Assert.True(File.Exists(Path.Combine(AppPaths.DataDir, "transfer-history.json")));
            ReceiveHistory.Clear();
            Assert.Empty(ReceiveHistory.All);
            Assert.Equal(3, changed);
            File.WriteAllText(Path.Combine(AppPaths.DataDir, "transfer-history.json"), "broken");
            ReceiveHistory.Add(Session(1, 1));
            Assert.Single(ReceiveHistory.All);
        }
        finally { ReceiveHistory.Changed -= Count; }
    });

    [Theory]
    [InlineData("a.jpg", true)] [InlineData("گزارش.pdf", true)] [InlineData("a.exe", false)] [InlineData("photo.jpg.LNK", false)]
    [InlineData("a.hta", false)] [InlineData("a.msi", false)] [InlineData("noextension", false)] [InlineData("a.", false)]
    public void AReceivedProgramIsNeverStartedByOneClick(string name, bool open) => Assert.Equal(open, ReceiveHistory.SafeToOpen(name));

    [Fact]
    public void TheReceiveShortcutCanBeChangedAndTurnedOff() => DesktopThemeAndClockTests.RunSta(() => InTempData(() =>
    {
        var before = TransferShortcut.Pressed;
        try
        {
            Assert.Equal("Ctrl + Alt + D", new HotkeyBinding("x", "", "", TransferSettings.Current.HotkeyModifiers, TransferSettings.Current.HotkeyKey).Display);
            // taken inside the app: refused with a reason, not silently
            HotkeyRegistry.Report(new HotkeyBinding("test.other", "آزمایش", "کلید", 0x0007, 0x87), true); // Ctrl+Alt+Shift+F24
            Assert.Equal(HotkeyResult.ConflictInternal, TransferShortcut.Set(0x0007, 0x87));
            Assert.Null(TransferShortcut.Text);
            Assert.Contains("آزمایش", TransferShortcut.Status!.Detail);
            Assert.Equal(HotkeyResult.Ok, TransferShortcut.Set(0x0007, 0x86));
            Assert.Contains("F23", TransferShortcut.Text);
            TransferSettings.Reload();
            Assert.Equal(0x86, TransferSettings.Current.HotkeyKey);
            Assert.Equal(HotkeyResult.Disabled, TransferShortcut.Set(0, 0));
            Assert.Null(TransferShortcut.Text);
        }
        finally
        {
            HotkeyRegistry.Unregister(TransferShortcut.Id);
            HotkeyRegistry.Unregister("test.other");
            TransferShortcut.Pressed = before;
        }
    }));

    /// <summary>Every change of any setting starts the watcher again; a file it is still checking must not be forgotten.</summary>
    [Fact]
    public async Task ChangingSettingsDoesNotForgetAFreshDownload()
    {
        string dir = Directory.CreateTempSubdirectory().FullName;
        using var watcher = new AutoOrganizeWatcher();
        try
        {
            watcher.Start(dir);
            File.WriteAllText(Path.Combine(dir, "عکس.jpg"), "x");
            for (int i = 0; i < 40 && File.Exists(Path.Combine(dir, "عکس.jpg")); i++) { await Task.Delay(500); watcher.Start(dir); }
            Assert.False(File.Exists(Path.Combine(dir, "عکس.jpg")));
            Assert.Single(Directory.GetFiles(dir, "عکس.jpg", SearchOption.AllDirectories));
        }
        finally { watcher.Stop(); Directory.Delete(dir, true); }
    }

    // ---------------------------------------------------------------- caption buttons

    [Fact]
    public void PersianWindowsKeepTheirCaptionButtonsOnTheRight() => DesktopThemeAndClockTests.RunSta(() =>
    {
        var w = new Window();
        ToolUi.Style(w);
        var content = new Grid { Children = { new TextBlock() } };
        w.Content = content; // set after the style, as most windows do
        Assert.Equal(FlowDirection.LeftToRight, w.FlowDirection);
        Assert.Equal(FlowDirection.RightToLeft, content.FlowDirection);
        Assert.Equal(FlowDirection.RightToLeft, ((TextBlock)content.Children[0]).FlowDirection);
        var next = new Grid();
        w.Content = next; // replaced later
        Assert.Equal(FlowDirection.RightToLeft, next.FlowDirection);
        Assert.Same(next, UiHost.TakeContent(w)); // hosted elsewhere it stays right to left
        Assert.Equal(FlowDirection.RightToLeft, next.FlowDirection);
        var chosen = RtlWindow.Use(new Window { Content = new Grid { FlowDirection = FlowDirection.LeftToRight } });
        Assert.Equal(FlowDirection.LeftToRight, ((Grid)chosen.Content).FlowDirection);
        w.Close(); chosen.Close();
    });

    /// <summary>A window with a caption must not be right-to-left itself; borderless ones have no buttons.</summary>
    [Fact]
    public void NoWindowWithACaptionIsMirrored()
    {
        string? root = AppContext.BaseDirectory;
        while (root != null && !File.Exists(Path.Combine(root, "Shamsa.csproj"))) root = Path.GetDirectoryName(root);
        if (root == null) return;
        foreach (var file in Directory.EnumerateFiles(root, "*.xaml", SearchOption.AllDirectories).Where(f => !f.Contains(@"\obj\") && !f.Contains(@"\bin\") && !f.Contains(@"\stage\")))
        {
            string text = File.ReadAllText(file);
            if (!text.StartsWith("<Window", StringComparison.Ordinal)) continue;
            string tag = text[..text.IndexOf('>')];
            Assert.True(!tag.Contains("FlowDirection=\"RightToLeft\"") || tag.Contains("WindowStyle=\"None\""), Path.GetFileName(file));
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TitleBarInfoEx
    {
        public int Size, Left, Top, Right, Bottom;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 6)] public int[] States;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 24)] public int[] Rects;
    }
    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr w, ref TitleBarInfoEx info);

    /// <summary>Asks Windows where the close button of a shown window really is (NEGAR_LIVE_MENU=1).</summary>
    [Fact]
    public void LiveCloseButtonIsOnTheRight()
    {
        if (Environment.GetEnvironmentVariable("NEGAR_LIVE_MENU") != "1") return;
        DesktopThemeAndClockTests.RunSta(() =>
        {
            var w = new Window { Title = "آزمایش", Width = 500, Height = 200, ShowActivated = false, ShowInTaskbar = false };
            ToolUi.Style(w);
            w.Content = new Grid();
            w.Show();
            var info = new TitleBarInfoEx { Size = Marshal.SizeOf<TitleBarInfoEx>(), States = new int[6], Rects = new int[24] };
            SendMessage(new WindowInteropHelper(w).Handle, 0x033F, IntPtr.Zero, ref info);
            int close = (info.Rects[20] + info.Rects[22]) / 2, middle = (info.Left + info.Right) / 2;
            w.Close();
            log.WriteLine($"close button at {close}, middle of the caption {middle}");
            Assert.True(close > middle);
        });
    }
}
