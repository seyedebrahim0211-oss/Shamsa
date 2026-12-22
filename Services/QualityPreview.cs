using System.Windows.Media.Imaging;

namespace Shamsa.Services;

/// <summary>The same picture before and after compression. <see cref="AfterBytes"/> is 0 for videos (only a piece was encoded).</summary>
public sealed record QualityPair(BitmapSource Before, BitmapSource After, long OriginalBytes, long AfterBytes);

/// <summary>
/// Shows what compression will do to a file before anything is written: pictures are really compressed once, of a video
/// one second around the chosen moment is, with the arguments of the real run.
/// </summary>
public static class QualityPreview
{
    private const double PieceSeconds = 1.0;
    private const int MaxSide = 3000;

    public static bool Supports(string path) => FileKinds.Of(path) is FileKind.Image or FileKind.Video
        && !path.EndsWith(".gif", StringComparison.OrdinalIgnoreCase) && ConverterService.IsSupported(path, "compress");

    /// <param name="position">Where in a video to look, 0..1.</param>
    public static async Task<QualityPair> CreateAsync(string path, CompressionSettings settings, double position, CancellationToken ct)
    {
        string ffmpeg = FfmpegManager.GetFfmpegPath() ?? throw new InvalidOperationException("برای مقایسه به موتور FFmpeg نیاز است؛ از «تنظیمات و به‌روزرسانی» نصبش کن.");
        string dir = Path.Combine(Path.GetTempPath(), "Negarkhaneh", "compare", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var opts = settings.Clone();
            var meta = await Task.Run(() => MediaProbeService.GetMediaMeta(path), ct);
            bool video = FileKinds.Of(path) == FileKind.Video;
            string packed = Path.Combine(dir, "packed" + ConverterService.GetOutputSpec(path, "compress", opts).Extension);
            string before = Path.Combine(dir, "before.png"), after = Path.Combine(dir, "after.png");
            string crop = ConverterService.AspectCropFilter(opts.AspectMode); // cropped the same way, otherwise the two would not line up
            string[] piece = [];

            List<string> args;
            if (video)
            {
                var streams = await FfmpegProbe.ProbeAsync(ffmpeg, path, ct);
                double duration = streams.DurationSeconds > 0 ? streams.DurationSeconds : meta.DurationSeconds;
                meta = meta with { DurationSeconds = duration };
                if (SettingsService.Current.HardwareEncoding) opts.HardwareEncoder = await HardwareEncoders.ChooseAsync(ffmpeg, opts.VideoCodec == 1, ct);
                double start = Math.Clamp(position * duration - PieceSeconds / 2, 0, Math.Max(0, duration - PieceSeconds));
                piece = ["-ss", start.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture), "-t", "1"];
                args = ConverterService.BuildArguments("compress", path, packed, opts, meta, streams);
                args.InsertRange(args.IndexOf("-i"), piece);
            }
            else args = ConverterService.BuildArguments("compress", path, packed, opts, meta);

            var (ok, error) = await ConverterService.RunFfmpegAsync(ffmpeg, args, null, ct);
            ct.ThrowIfCancellationRequested();
            if (!ok || !File.Exists(packed)) throw new InvalidDataException("این فایل برای مقایسه باز نشد: " + error);

            async Task<bool> Picture(string input, string output, string[] seek, string filter, int frame)
            {
                List<string> a = ["-hide_banner", "-nostdin", "-y", .. seek, "-i", input];
                string limit = $"scale='min({MaxSide},iw)':'min({MaxSide},ih)':force_original_aspect_ratio=decrease";
                string pick = video ? $"select=gte(n\\,{frame})" : "";
                a.AddRange(["-vf", string.Join(",", new[] { pick, filter, limit }.Where(f => f.Length > 0)), "-frames:v", "1", "-pix_fmt", "rgba", output]);
                return (await ConverterService.RunFfmpegAsync(ffmpeg, a, null, ct)).Ok && File.Exists(output);
            }
            // The same picture of both, and not the first one: that is always stored in better quality than the rest.
            foreach (int frame in video ? new[] { 12, 3, 0 } : [0])
                if (await Picture(path, before, piece, crop, frame) && await Picture(packed, after, [], "", frame))
                    return new QualityPair(Load(before), Load(after), new FileInfo(path).Length, video ? 0 : new FileInfo(packed).Length);
            ct.ThrowIfCancellationRequested();
            throw new InvalidDataException("تصویر این فایل برای مقایسه خوانده نشد.");
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private static BitmapImage Load(string file)
    {
        var b = new BitmapImage();
        b.BeginInit(); b.CacheOption = BitmapCacheOption.OnLoad; b.UriSource = new Uri(file); b.CreateOptions = BitmapCreateOptions.IgnoreImageCache; b.EndInit();
        b.Freeze();
        return b;
    }
}
