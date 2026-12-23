using System.Globalization;
using System.Windows.Media.Imaging;

namespace Shamsa.Services;

/// <summary>Seconds: the frame to use when <see cref="ImagePath"/> is null. FirstFrame: also show the cover as the first moment of the film. LimitMb: largest allowed file, 0 = none.</summary>
public sealed record CoverRequest(string Video, double Seconds, string? ImagePath, bool FirstFrame, int LimitMb = 0);

/// <summary>
/// Gives a video a cover: a frame of its own or another picture. The cover is attached to the file (Explorer, players)
/// and, when wanted, also becomes its first three frames, because most messengers show the first frame.
/// The original file is never changed.
/// </summary>
public static class VideoCover
{
    private const int AttachedSide = 1280;

    /// <summary>The whole picture on a blurred copy of itself, so nothing is cut off and there are no black bars.</summary>
    public static string FitFilter(int width, int height) =>
        $"[0:v]format=rgb24,split[a][b];[a]scale={width}:{height}:force_original_aspect_ratio=increase,crop={width}:{height},gblur=sigma={Math.Max(6, Math.Max(width, height) / 40)}[back];" +
        $"[b]scale={width}:{height}:force_original_aspect_ratio=decrease[front];[back][front]overlay=(W-w)/2:(H-h)/2,setsar=1";

    public static List<string> FitArguments(string image, int width, int height, string output) =>
        ["-hide_banner", "-nostdin", "-y", "-i", image, "-filter_complex", FitFilter(width, height), "-frames:v", "1", "-update", "1", output];

    /// <summary>Lossless: every stream is copied and the picture attached. Null when the streams do not fit into an MP4.</summary>
    public static List<string>? AttachArguments(string video, string cover, string output, MediaStreams streams)
    {
        List<string> args = ["-hide_banner", "-nostdin", "-y", "-i", video];
        if (Path.GetExtension(output).Equals(".mkv", StringComparison.OrdinalIgnoreCase))
            args.AddRange(["-map", "0:V", "-map", "0:a?", "-map", "0:s?", "-c", "copy", "-attach", cover, "-metadata:s:t:0", "mimetype=image/jpeg", "-metadata:s:t:0", "filename=cover.jpg"]);
        else
        {
            if (ConverterService.BuildRemuxArguments("mp4", video, output, streams) == null) return null;
            args.AddRange(["-i", cover, "-map", "0:V:0", "-map", "0:a?", "-map", "1:v:0", "-c", "copy", "-disposition:v:1", "attached_pic"]);
            if (streams.VideoCodec == "hevc") args.AddRange(["-tag:v:0", "hvc1"]);
            args.AddRange(["-movflags", "+faststart"]);
        }
        args.AddRange(["-progress", "pipe:1", "-nostats", output]);
        return args;
    }

    /// <summary>New encode at the quality of the original. <paramref name="frame"/> (size of the film) replaces the first three frames unless null.</summary>
    public static List<string> EncodeArguments(string video, string cover, string? frame, int width, int height, string output, MediaStreams streams, long sourceBytes)
    {
        List<string> args = ["-hide_banner", "-nostdin", "-y", "-i", video, "-i", cover];
        if (frame != null) args.AddRange(["-i", frame]);
        string filter = $"[0:V:0]scale={width}:{height},setsar=1" + (frame != null ? "[film];[film][2:v]overlay=enable='lt(n,3)'" : "") + ",format=yuv420p[out]";
        args.AddRange(["-filter_complex", filter, "-map", "[out]", "-map", "0:a?", "-map", "1:v:0", "-c:v:0", "libx264", "-preset", "fast", "-crf", "18"]);
        if (streams.DurationSeconds > 1 && sourceBytes > 0)
        {
            // Not larger than the original without a reason; H.264 needs more bits than the newer codecs.
            double source = sourceBytes * 8.0 / streams.DurationSeconds / 1000 * (streams.VideoCodec is "hevc" or "av1" or "vp9" ? 1.7 : 1.15);
            long cap = (long)Math.Max(300, source);
            args.AddRange(["-maxrate:v:0", $"{cap}k", "-bufsize:v:0", $"{cap * 2}k"]);
        }
        args.AddRange(["-c:v:1", "copy", "-disposition:v:1", "attached_pic"]);
        args.AddRange(streams.AudioCodec is "aac" or "mp3" or "ac3" or "eac3" or "alac" ? ["-c:a", "copy"] : ["-c:a", "aac", "-b:a", "160k"]);
        args.AddRange(["-movflags", "+faststart", "-progress", "pipe:1", "-nostats", output]);
        return args;
    }

    /// <summary>Cover and size limit in one encode, so the picture loses quality only once.</summary>
    public static List<string> LimitedArguments(string video, string cover, string frame, int width, int height, string output, MediaStreams streams, VideoPlan plan) =>
    [
        "-hide_banner", "-nostdin", "-y", "-i", video, "-i", cover, "-i", frame, "-filter_complex",
        $"[0:V:0]{(plan.HalfRate ? $"fps={(streams.Fps / 2).ToString("0.###", CultureInfo.InvariantCulture)}," : "")}scale={width}:{height},setsar=1[film];[2:v]scale={width}:{height},setsar=1[pic];[film][pic]overlay=enable='lt(n,3)',format=yuv420p[out]",
        "-map", "[out]", "-map", "0:a?", "-map", "1:v:0", "-c:v", "libx264", "-preset", "medium",
        "-b:v", $"{plan.VideoKbps}k", "-maxrate", $"{plan.VideoKbps * 5 / 2}k", "-bufsize", $"{plan.VideoKbps * 5}k",
        "-c:v:1", "copy", "-disposition:v:1", "attached_pic", "-c:a", "aac", "-b:a", $"{Math.Max(24, plan.AudioKbps)}k",
        "-movflags", "+faststart", "-progress", "pipe:1", "-nostats", output
    ];

    private static async Task<(bool Ok, string Error)> EncodeLimitedAsync(string ffmpeg, CoverRequest request, string cover, string frame, int w, int h, string output,
        MediaStreams streams, Action<double> report, CancellationToken ct)
    {
        long limit = request.LimitMb * 1024L * 1024L, source = new FileInfo(request.Video).Length;
        var opts = ConverterService.ApplyPreset(new CompressionSettings(), "eitaa");
        opts.TargetVideoSizeMb = request.LimitMb;
        opts.BitrateScale = Math.Clamp(1 - new FileInfo(cover).Length / (double)limit, 0.2, 1);
        var meta = MediaProbeService.GetMediaMeta(request.Video) with { Width = w, Height = h, DurationSeconds = streams.DurationSeconds, SizeBytes = long.MaxValue / 2 };
        for (int again = 0; ; again++)
        {
            var plan = ConverterService.PlanVideo(opts, meta, streams);
            if (plan.VideoKbps == 0) plan = plan with { VideoKbps = 4000 }; // about a second long: the limit does not matter
            if (streams.DurationSeconds > 1)
                plan = plan with { VideoKbps = Math.Min(plan.VideoKbps, (long)Math.Max(300, source * 8.0 / streams.DurationSeconds / 1000 * (streams.VideoCodec is "hevc" or "av1" or "vp9" ? 1.7 : 1.15))) };
            var (ow, oh) = ConverterService.ComputeTargetDimensions(w, h, FileKind.Video, opts);
            if (plan.MaxSide > 0 && plan.MaxSide < Math.Max(ow, oh))
            {
                double f = plan.MaxSide / (double)Math.Max(ow, oh);
                (ow, oh) = (Math.Max(2, (int)(ow * f) / 2 * 2), Math.Max(2, (int)(oh * f) / 2 * 2));
            }
            var run = await ConverterService.EncodeAsync(ffmpeg, LimitedArguments(request.Video, cover, frame, ow, oh, output, streams, plan), report, ct, streams.DurationSeconds);
            if (!run.Ok || again == 2 || new FileInfo(output).Length is var size && size <= limit) return run;
            opts.BitrateScale = Math.Clamp(opts.BitrateScale * limit / size * 0.96, 0.2, 1);
        }
    }

    /// <summary>One upright frame in full size; a moment behind the last frame falls back to the first one.</summary>
    internal static async Task<bool> SaveFrameAsync(string ffmpeg, string video, double seconds, string png, CancellationToken ct)
    {
        foreach (double at in new[] { Math.Max(0, seconds), 0 })
        {
            var (ok, _) = await ConverterService.RunFfmpegAsync(ffmpeg, ["-hide_banner", "-nostdin", "-y", "-ss", at.ToString("0.###", CultureInfo.InvariantCulture),
                "-i", video, "-map", "0:V:0", "-frames:v", "1", "-update", "1", png], null, ct);
            if (ok && File.Exists(png) && new FileInfo(png).Length > 0) return true;
        }
        return false;
    }

    internal static (int Width, int Height) SizeOf(string picture)
    {
        using var s = File.OpenRead(picture);
        var frame = BitmapDecoder.Create(s, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None).Frames[0];
        return (Math.Max(2, frame.PixelWidth / 2 * 2), Math.Max(2, frame.PixelHeight / 2 * 2));
    }

    public static async Task<ConversionResult> ApplyAsync(CoverRequest request, IProgress<double>? progress, CancellationToken ct)
    {
        static ConversionResult Fail(string why) => new(false, why, Array.Empty<string>());
        if (FfmpegManager.GetFfmpegPath() is not { } ffmpeg) return Fail("FFmpeg نصب نیست.");
        string work = Path.Combine(Path.GetTempPath(), "Negarkhaneh", "cover_" + Guid.NewGuid().ToString("N")[..10]);
        string? output = null;
        try
        {
            Directory.CreateDirectory(work);
            var streams = await FfmpegProbe.ProbeAsync(ffmpeg, request.Video, ct);
            if (!streams.HasVideo) return Fail("در این فایل تصویری پیدا نشد.");
            string frame = Path.Combine(work, "frame.png"), full = frame, attached = Path.Combine(work, "cover.jpg");
            if (!await SaveFrameAsync(ffmpeg, request.Video, request.Seconds, frame, ct)) return Fail("فریم ویدیو خوانده نشد؛ فایل خراب یا ناقص است.");
            var (w, h) = SizeOf(frame);
            if (request.ImagePath is { } image)
            {
                full = Path.Combine(work, "full.png");
                var fit = await ConverterService.RunFfmpegAsync(ffmpeg, FitArguments(image, w, h, full), null, ct);
                if (!fit.Ok || !File.Exists(full)) return Fail("این عکس باز نشد: " + fit.Error);
            }
            int side = request.LimitMb > 0 ? 640 : AttachedSide; // every kilobyte of the cover is missing from the film
            var jpg = await ConverterService.RunFfmpegAsync(ffmpeg, ["-hide_banner", "-nostdin", "-y", "-i", full, "-vf",
                $"scale='min({side},iw)':'min({side},ih)':force_original_aspect_ratio=decrease,format=yuvj420p", "-q:v", "2", "-frames:v", "1", "-update", "1", attached], null, ct);
            if (!jpg.Ok) return Fail("کاور ساخته نشد: " + jpg.Error);

            string name = Path.Combine(Path.GetDirectoryName(request.Video)!, Path.GetFileNameWithoutExtension(request.Video) + (request.LimitMb > 0 ? "_eitaa" : "_cover"));
            bool mkv = request.LimitMb == 0 && Path.GetExtension(request.Video).Equals(".mkv", StringComparison.OrdinalIgnoreCase) && !request.FirstFrame;
            output = ConverterService.GetUniquePath(name + (mkv ? ".mkv" : ".mp4"));
            (bool Ok, string Error) run = (false, "");
            void Report(double f) => progress?.Report(f);
            if (request.LimitMb > 0)
                run = await EncodeLimitedAsync(ffmpeg, request, attached, full, w, h, output, streams, Report, ct);
            else if (!request.FirstFrame && AttachArguments(request.Video, attached, output, streams) is { } copy)
                run = await ConverterService.RunFfmpegAsync(ffmpeg, copy, Report, ct, streams.DurationSeconds);
            if (!run.Ok && request.LimitMb == 0)
            {
                if (mkv) { Delete(output); output = ConverterService.GetUniquePath(name + ".mp4"); }
                run = await ConverterService.RunFfmpegAsync(ffmpeg, EncodeArguments(request.Video, attached, request.FirstFrame ? full : null, w, h, output, streams, new FileInfo(request.Video).Length),
                    Report, ct, streams.DurationSeconds);
            }
            if (run.Ok && File.Exists(output) && new FileInfo(output).Length > 0)
            {
                long size = new FileInfo(output).Length;
                string text = $"{(request.LimitMb > 0 ? "آمادهٔ ایتا" : "کاور گذاشته شد")}: {Path.GetFileName(output)} ({FileKinds.FormatSize(size)})";
                if (request.LimitMb > 0 && size > (request.LimitMb + 1) * 1048576L) text += " ⚠ این ویدیو خیلی بلند است و در ۲۰ مگابایت جا نشد؛ از «تقسیم به قسمت‌ها» استفاده کنید.";
                else if (request.LimitMb > 0 && streams.DurationSeconds > 8 * 60) text += "  برای کیفیت بهترِ ویدیوی بلند، «تقسیم به قسمت‌ها» را هم امتحان کنید.";
                return new ConversionResult(true, text, new[] { output });
            }
            Delete(output);
            AppLog.Warn("Cover failed: " + run.Error);
            return Fail("گذاشتن کاور ناموفق بود: " + run.Error);
        }
        catch (OperationCanceledException) { Delete(output); return Fail("لغو شد."); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            Delete(output);
            AppLog.Warn("Cover: " + ex.Message);
            return Fail("گذاشتن کاور ناموفق بود: " + ex.Message);
        }
        finally { try { Directory.Delete(work, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } }
    }

    private static void Delete(string? file)
    {
        try { if (file != null) File.Delete(file); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
