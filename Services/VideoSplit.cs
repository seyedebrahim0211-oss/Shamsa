using System.Globalization;

namespace Shamsa.Services;

/// <summary>
/// Cuts a long video into parts that each fit a messenger's limit, so quality does not have to pay for the length.
/// A video that is already economical is cut without re-encoding; otherwise every part gets the whole limit for itself.
/// </summary>
public static class VideoSplit
{
    public const int LimitMb = 19; // Eitaa: 20
    private const long Limit = LimitMb * 1024L * 1024L;
    private const int FewParts = 10;

    /// <summary>ResolutionMode: see <see cref="CompressionSettings.ResolutionMode"/>. MaxKbps: more would be wasted, the original has no more.</summary>
    public readonly record struct Plan(int Parts, int ResolutionMode, double MaxKbps, bool Copy);

    /// <summary>Good quality first; the picture gets smaller only when there would be too many parts to send.</summary>
    public static Plan PlanFor(MediaStreams s, long bytes, double seconds)
    {
        double source = bytes * 8.0 / Math.Max(1, seconds) / 1000;
        double sourceAsH264 = source * (s.VideoCodec is "hevc" or "av1" or "vp9" ? 1.6 : 1.05);
        double rate = s.Fps > 1 ? Math.Clamp(s.Fps, 10, 30) : 30;
        int sound = s.HasAudio ? 128 : 0;
        double Wanted(int mode)
        {
            var (w, h) = ConverterService.ComputeTargetDimensions(s.Width, s.Height, FileKind.Video, new CompressionSettings { ResolutionMode = mode });
            return Math.Min(sourceAsH264, Math.Max(200, w * (double)h * rate * 0.045 / 1000) + sound);
        }
        int parts = 2;
        foreach (int mode in new[] { 2, 3, 7, 4 })
        {
            parts = Math.Max(2, (int)Math.Ceiling(Wanted(mode) * 1000 / 8 * seconds / (Limit * 0.94)));
            if (parts <= FewParts) break;
        }
        // Every part may fill the limit: use the largest picture that still looks good with it.
        double room = Limit * 0.94 * 8 / 1000 / (seconds / parts);
        int best = new[] { 1, 2, 3, 7, 4 }.FirstOrDefault(m => Wanted(m) <= room, 4);
        var plan = new Plan(parts, best, sourceAsH264 * 1.1, false);
        bool fits = s.VideoCodec == "h264" && s.AudioCodec is null or "aac" or "mp3";
        int copied = Math.Max(2, (int)Math.Ceiling(bytes / (Limit * 0.9)));
        return fits && copied <= Math.Max(plan.Parts, 3) ? plan with { Parts = copied, Copy = true } : plan;
    }

    public static List<string> CopyArguments(string input, string pattern, int parts, double seconds) =>
    [
        "-hide_banner", "-nostdin", "-y", "-i", input, "-map", "0:V:0", "-map", "0:a:0?", "-c", "copy", "-f", "segment",
        "-segment_times", string.Join(",", Enumerable.Range(1, parts - 1).Select(i => (seconds * i / parts).ToString("0.###", CultureInfo.InvariantCulture))),
        "-reset_timestamps", "1", "-segment_start_number", "1", "-segment_format", "mp4", "-segment_format_options", "movflags=+faststart",
        "-progress", "pipe:1", "-nostats", pattern
    ];

    /// <summary>Writes the parts into <paramref name="folder"/>, which is removed again when anything goes wrong.</summary>
    /// <param name="worth">Size the original had, when <paramref name="file"/> is a larger lossless-like copy of it; 0 = the file itself.</param>
    internal static async Task<(bool Ok, string Error)> RunAsync(string ffmpeg, string file, string folder, Action<double> report, CancellationToken ct, long worth = 0)
    {
        var streams = await FfmpegProbe.ProbeAsync(ffmpeg, file, ct);
        long bytes = new FileInfo(file).Length;
        double seconds = streams.DurationSeconds;
        if (!streams.HasVideo || seconds < 2) return (false, "طول این ویدیو خوانده نشد؛ فایل خراب یا ناقص است.");
        if (bytes <= Limit) return (false, "این ویدیو از قبل زیر ۲۰ مگابایت است و نیازی به تقسیم ندارد.");
        string name = Path.GetFileNameWithoutExtension(file);
        bool done = false;
        try
        {
            Directory.CreateDirectory(folder);
            bool copy = worth > 0 && worth < bytes;
            var plan = PlanFor(streams, copy ? worth : bytes, seconds);
            if (copy) plan = plan with { Copy = false };
            if (plan.Copy)
            {
                // The cut falls on the next key picture, so parts differ in size: try a few more when one is too big.
                for (int n = plan.Parts; n <= plan.Parts + 3 && !done; n++)
                {
                    var run = await ConverterService.RunFfmpegAsync(ffmpeg, CopyArguments(file, "part%03d.mp4", n, seconds), f => report(f * 0.95), ct, seconds, folder);
                    var made = Directory.GetFiles(folder);
                    done = run.Ok && made.Length > 1 && made.All(f => new FileInfo(f).Length is > 0 and <= Limit);
                    if (!done) foreach (var f in made) File.Delete(f);
                }
                if (done) Name(folder, name);
            }
            if (!done) await EncodeAsync(ffmpeg, file, folder, name, streams, seconds, plan with { Copy = false }, report, ct);
            done = true;
            report(1);
            return (true, "");
        }
        catch (InvalidDataException ex) { return (false, ex.Message); }
        finally
        {
            if (!done) try { Directory.Delete(folder, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private static string PartName(string name, int n, int of) => $"{name}_{n.ToString("D" + of.ToString(CultureInfo.InvariantCulture).Length, CultureInfo.InvariantCulture)}.mp4";

    private static void Name(string folder, string name)
    {
        var files = Directory.GetFiles(folder).Order(StringComparer.Ordinal).ToList();
        for (int i = 0; i < files.Count; i++) File.Move(files[i], Path.Combine(folder, PartName(name, i + 1, files.Count)));
    }

    private static async Task EncodeAsync(string ffmpeg, string file, string folder, string name, MediaStreams streams, double seconds, Plan plan, Action<double> report, CancellationToken ct)
    {
        double length = seconds / plan.Parts;
        var meta = MediaProbeService.GetMediaMeta(file) with { DurationSeconds = length, SizeBytes = long.MaxValue / 2 };
        for (int i = 0; i < plan.Parts; i++)
        {
            string output = Path.Combine(folder, PartName(name, i + 1, plan.Parts));
            var opts = ConverterService.ApplyPreset(new CompressionSettings(), "eitaa");
            opts.ResolutionMode = plan.ResolutionMode;
            // No more bits than the original had to offer.
            opts.BitrateScale = Math.Clamp(plan.MaxKbps * 1000 / 8 * length / Limit, 0.2, 1);
            for (int again = 0; ; again++)
            {
                var args = ConverterService.BuildArguments("compress", file, output, opts, meta, streams with { DurationSeconds = length });
                args.InsertRange(args.IndexOf("-i"), ["-ss", (i * length).ToString("0.###", CultureInfo.InvariantCulture), "-t", length.ToString("0.###", CultureInfo.InvariantCulture)]);
                var run = await ConverterService.EncodeAsync(ffmpeg, args, f => report((i + f) / plan.Parts), ct, length);
                if (!run.Ok) throw new InvalidDataException($"ساخت قسمت {i + 1} ناموفق بود: {run.Error}");
                long size = new FileInfo(output).Length;
                if (size <= Limit) break;
                if (again == 2) throw new InvalidDataException($"قسمت {i + 1} در سقف حجم جا نشد.");
                opts.BitrateScale = Math.Clamp(opts.BitrateScale * Limit / size * 0.96, 0.2, 1);
            }
        }
    }
}
