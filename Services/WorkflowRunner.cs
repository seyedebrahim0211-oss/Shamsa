using System.Globalization;
using System.Windows.Media.Imaging;

namespace Shamsa.Services;

/// <summary>
/// Runs a workflow on files. Steps in the middle are written almost without loss into a temporary folder, so quality is
/// given up only once, in the last encode. The original is never changed, moved or deleted.
/// </summary>
internal static class WorkflowRunner
{
    private const int EitaaMb = VideoSplit.LimitMb;
    private static readonly string[] Encoding = ["crop", "subburn", "speed", "watermark", "frame", "compress", "split", "strip", "silence", "normalize"];
    private static bool Encodes(string step) => Encoding.Contains(ConverterService.ParseAction(step).Verb);

    public static async Task<ConversionResult> RunAsync(ConverterService converter, IReadOnlyList<string> items, string? id, IProgress<ConversionProgress>? progress, CancellationToken ct)
    {
        ConversionResult Fail(string why) => new(false, why, Array.Empty<string>(), null, items);
        if (MediaWorkflows.Find(id) is not { } flow) return Fail("این دستور کار پیدا نشد؛ شاید حذف شده باشد.");
        if (MediaWorkflows.Problem(flow, items) is { } problem) return Fail($"«{flow.Name}» اجرا نشد: {problem}");
        if (FfmpegManager.GetFfmpegPath() is not { } ffmpeg) return Fail("FFmpeg نصب نیست.");
        var chosen = items.ToHashSet(StringComparer.OrdinalIgnoreCase);
        // A folder that was run before contains its own results.
        var files = ConverterService.ExpandInputs(items, flow.Action).Where(f => chosen.Contains(f)
            || !(Path.GetFileNameWithoutExtension(f).EndsWith(MediaWorkflows.ReadySuffix, StringComparison.OrdinalIgnoreCase) || Path.GetFileName(Path.GetDirectoryName(f)) == MediaWorkflows.ReadyFolder)).ToList();
        if (files.Count == 0) return Fail($"«{flow.Name}» برای این فایل‌ها کاری ندارد.");

        var outputs = new List<string>();
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var failed = new List<string>();
        var notes = new List<string>();
        string error = "";
        for (int n = 0; n < files.Count; n++)
        {
            string file = files[n];
            int index = n;
            try
            {
                string output = await OneAsync(converter, ffmpeg, flow, file, items, files.Count(FileKinds.IsVideo), notes,
                    (f, step) => progress?.Report(new ConversionProgress(index, files.Count, $"{MediaWorkflow.StepLabel(step)} · {Path.GetFileName(file)}", f)), ct);
                outputs.Add(output);
                map[file] = output;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException or DllNotFoundException)
            {
                AppLog.Warn($"Workflow {flow.Name} on {file}: {ex.Message}");
                failed.Add(file);
                if (error == "") error = $"{Path.GetFileName(file)}: {ex.Message}";
            }
        }
        if (outputs.Count == 0) return new ConversionResult(false, $"«{flow.Name}» انجام نشد. {error}", outputs, map, failed);
        string text = outputs.Count == 1 && failed.Count == 0
            ? $"«{flow.Name}» آماده شد: {Path.GetFileName(outputs[0])}" + (File.Exists(outputs[0]) ? $" ({FileKinds.FormatSize(new FileInfo(outputs[0]).Length)})" : "")
            : $"«{flow.Name}»: {outputs.Count} فایل آماده شد";
        if (failed.Count > 0) text += $" | {failed.Count} فایل انجام نشد. {error}";
        foreach (var note in notes.Distinct()) text += " | " + note;
        return new ConversionResult(true, text, outputs, map, failed);
    }

    private static async Task<string> OneAsync(ConverterService converter, string ffmpeg, MediaWorkflow flow, string file, IReadOnlyList<string> inputs, int videos,
        List<string> notes, Action<double, string> report, CancellationToken ct)
    {
        string dir = Path.GetDirectoryName(file)!, name = Path.GetFileNameWithoutExtension(file), originalExt = Path.GetExtension(file).ToLowerInvariant();
        var kind = FileKinds.FromExtension(originalExt);
        bool video = kind == FileKind.Video;
        long source = new FileInfo(file).Length;
        if (source == 0) throw new InvalidDataException("فایل خالی است.");
        var streams = kind == FileKind.Image ? MediaStreams.Empty : await FfmpegProbe.ProbeAsync(ffmpeg, file, ct);
        if (video && !streams.HasVideo) throw new InvalidDataException("در این فایل تصویری پیدا نشد؛ فایل خراب یا ناقص است.");

        bool inbox = flow.WatchFolder != "" && MediaWorkflows.SameFolder(flow.WatchFolder, dir);
        string target = inbox ? Path.Combine(dir, MediaWorkflows.ReadyFolder) : dir;
        string Target(string ext) => ConverterService.GetUniquePath(Path.Combine(target, name + (inbox ? "" : MediaWorkflows.ReadySuffix) + ext));

        string work = Path.Combine(Path.GetTempPath(), "Negarkhaneh", "flow_" + Guid.NewGuid().ToString("N")[..10]);
        try
        {
            Directory.CreateDirectory(work);
            var steps = flow.StepsFor(file);
            string? subtitle = null;
            if (steps.Remove("listen"))
            {
                report(0, "listen");
                subtitle = await SubtitleAsync(ffmpeg, file, inputs, videos, streams, work, f => report(f * 0.2, "listen"), notes, ct);
                if (subtitle == null) steps.RemoveAll(s => s.StartsWith("subburn", StringComparison.Ordinal));
                if (steps.Count == 0) return subtitle ?? throw new InvalidDataException("گفتار فارسی در این ویدیو شنیده نشد.");
            }
            double from = subtitle != null ? 0.2 : 0;
            if (steps.Contains("split") && source <= EitaaMb * 1048576L)
            {
                // Small enough already, but the other steps make a new file, which has to stay small too.
                int at = steps.IndexOf("split");
                if (steps.Count(Encodes) > 1) steps[at] = "compress:eitaa"; else steps.RemoveAt(at);
            }

            string current = file;
            string? picture = null, cover = null;
            int width = 0, height = 0, last = steps.FindLastIndex(s => Encodes(s));
            string? gpu = video && SettingsService.Current.HardwareEncoding ? await HardwareEncoders.ChooseAsync(ffmpeg, hevc: false, ct) : null;

            for (int i = 0; i < steps.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                string step = steps[i];
                var (verb, preset) = ConverterService.ParseAction(step);
                int index = i;
                void Report(double f) => report(from + (1 - from) * (index + Math.Clamp(f, 0, 1)) / steps.Count, step);
                Report(0);
                bool middle = i < last;
                var opts = ConverterService.ApplyPreset(SettingsService.Current.Compression, verb == "compress" ? preset : null);
                string FinalExt(string action) => ConverterService.GetOutputSpec(file, action, opts).Extension is var e && video && e == ".webm" ? ".mp4" : e;
                string Next(string finalExt)
                {
                    string folder = Directory.CreateDirectory(Path.Combine(work, index.ToString(CultureInfo.InvariantCulture))).FullName;
                    return Path.Combine(folder, name + (middle ? kind switch { FileKind.Video => ".mkv", FileKind.Audio => ".flac", _ => ".png" } : finalExt));
                }
                bool SoundFits(string output) => Path.GetExtension(output) is not (".mp4" or ".mov" or ".m4v") || streams.AudioCodec is null or "aac" or "mp3" or "ac3" or "eac3" or "alac" or "opus";

                if (verb == "picture")
                {
                    (picture, cover, width, height) = await PictureAsync(ffmpeg, flow, current, streams.DurationSeconds, flow.Size is "eitaa" or "wa" or "mb10" ? 640 : 1280, work, ct);
                    continue;
                }

                string next;
                (bool Ok, string Error) run;
                switch (verb)
                {
                    case "mute":
                        next = Next(FinalExt("mute"));
                        List<string> mute = ["-hide_banner", "-nostdin", "-y", "-i", current, "-map", "0:V:0", "-an"];
                        List<string> tail = Path.GetExtension(next) == ".mkv" ? ["-progress", "pipe:1", "-nostats", next] : ["-movflags", "+faststart", "-progress", "pipe:1", "-nostats", next];
                        List<string> tag = streams.VideoCodec == "hevc" && current == file && Path.GetExtension(next) != ".mkv" ? ["-tag:v", "hvc1"] : [];
                        run = await ConverterService.RunFfmpegAsync(ffmpeg, [.. mute, "-c:v", "copy", .. tag, .. tail], Report, ct, streams.DurationSeconds);
                        if (!run.Ok) run = await ConverterService.RunFfmpegAsync(ffmpeg, [.. mute, "-vf", "scale=trunc(iw/2)*2:trunc(ih/2)*2", "-c:v", "libx264", "-preset", "fast", "-crf", "18", "-pix_fmt", "yuv420p", .. tail], Report, ct, streams.DurationSeconds);
                        break;

                    case "frame":
                        next = Next(originalExt is ".mp4" or ".mov" or ".m4v" or ".mkv" ? originalExt : ".mp4");
                        run = await ConverterService.RunFfmpegAsync(ffmpeg, FrameArguments(current, picture!, width, height, next, streams, source, middle, !SoundFits(next)), Report, ct, streams.DurationSeconds);
                        break;

                    case "cover":
                        next = Next(Path.GetExtension(current).Equals(".mkv", StringComparison.OrdinalIgnoreCase) ? ".mkv" : ".mp4");
                        if (VideoCover.AttachArguments(current, cover!, next, await FfmpegProbe.ProbeAsync(ffmpeg, current, ct)) is not { } attach)
                        {
                            notes.Add("کاور به این نوع فایل پیوست نمی‌شود");
                            continue;
                        }
                        run = await ConverterService.RunFfmpegAsync(ffmpeg, attach, Report, ct, streams.DurationSeconds);
                        break;

                    case "split" when new FileInfo(current).Length > EitaaMb * 1048576L:
                    {
                        Directory.CreateDirectory(target);
                        string folder = Target("");
                        long worth = (long)(source * (streams.VideoCodec is "hevc" or "av1" or "vp9" ? 1.6 : 1));
                        run = await VideoSplit.RunAsync(ffmpeg, current, folder, Report, ct, current == file ? 0 : worth);
                        if (!run.Ok) throw new InvalidDataException(run.Error);
                        return folder;
                    }

                    default:
                        if (verb == "split") { verb = "mp4"; step = "mp4"; } // became small on the way: only the container changes
                        opts.HardwareEncoder = verb == "compress" && opts.VideoCodec == 1 && gpu != null ? await HardwareEncoders.ChooseAsync(ffmpeg, hevc: true, ct) : gpu;
                        opts.Intermediate = middle;
                        opts.SourceBytes = source;
                        if (cover != null && verb == "compress" && opts.TargetVideoSizeMb > 0)
                        {
                            opts.ReserveBytes = new FileInfo(cover).Length + 4096;
                            opts.BitrateScale = Math.Clamp(1 - opts.ReserveBytes / (opts.TargetVideoSizeMb * 1048576.0), 0.2, 1);
                        }
                        next = Next(FinalExt(step));
                        opts.EncodeAudio = !SoundFits(next);
                        var context = new ConverterService.JobContext(subtitle != null ? [current, subtitle] : [current], 1, null);
                        run = await converter.ProcessOneAsync(verb, step, current, next, opts, ffmpeg, Report, context, ct);
                        if (run.Ok && verb == "compress" && File.Exists(next))
                        {
                            long size = new FileInfo(next).Length, limit = opts.TargetVideoSizeMb * 1048576L - opts.ReserveBytes;
                            if (current == file && size >= source && Path.GetExtension(next).Equals(originalExt, StringComparison.OrdinalIgnoreCase)) File.Copy(file, next, true); // was better before
                            else if (video && opts.TargetVideoSizeMb > 0 && size > limit)
                            {
                                // The original was below the limit, the new version is not: now aim at the limit itself.
                                opts.SourceBytes = long.MaxValue / 2;
                                run = await converter.ProcessOneAsync(verb, step, current, next, opts, ffmpeg, Report, context, ct);
                            }
                            if (run.Ok && (video || opts.LimitAudio && kind == FileKind.Audio) && opts.TargetVideoSizeMb > 0 && new FileInfo(next).Length > (opts.TargetVideoSizeMb + 1) * 1048576L)
                                notes.Add($"⚠ «{Path.GetFileName(file)}» هنوز از سقف حجم بزرگ‌تر است؛ در خروجی، «تقسیم به قسمت‌ها» را انتخاب کنید");
                        }
                        break;
                }
                if (!run.Ok || !File.Exists(next) || new FileInfo(next).Length == 0) throw new InvalidDataException($"مرحلهٔ «{MediaWorkflow.StepLabel(step)}» ناموفق بود: {run.Error}");
                if (current != file) File.Delete(current); // the next steps need the space
                current = next;
            }

            Directory.CreateDirectory(target);
            string output = Target(Path.GetExtension(current));
            if (current == file) await Task.Run(() => File.Copy(file, output), ct); else await Task.Run(() => File.Move(current, output), ct);
            report(1, "cover");
            return output;
        }
        finally { try { Directory.Delete(work, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } }
    }

    /// <summary>The cover as the first three frames.</summary>
    private static List<string> FrameArguments(string video, string picture, int width, int height, string output, MediaStreams streams, long source, bool middle, bool encodeAudio)
    {
        List<string> args = ["-hide_banner", "-nostdin", "-y", "-i", video, "-i", picture, "-filter_complex",
            $"[0:V:0]scale={width}:{height},setsar=1[film];[film][1:v]overlay=enable='lt(n,3)',format=yuv420p[out]", "-map", "[out]", "-map", "0:a?",
            "-c:v", "libx264", "-preset", middle ? "veryfast" : "fast", "-crf", middle ? "14" : "18"];
        if (!middle && streams.DurationSeconds > 1)
        {
            long cap = (long)Math.Max(300, source * 8.0 / streams.DurationSeconds / 1000 * (streams.VideoCodec is "hevc" or "av1" or "vp9" ? 1.7 : 1.15));
            args.AddRange(["-maxrate", $"{cap}k", "-bufsize", $"{cap * 2}k"]);
        }
        args.AddRange(encodeAudio ? ["-c:a", "aac", "-b:a", "192k"] : ["-c:a", "copy"]);
        if (Path.GetExtension(output) != ".mkv") args.AddRange(["-movflags", "+faststart"]);
        args.AddRange(["-progress", "pipe:1", "-nostats", output]);
        return args;
    }

    /// <summary>The cover in the size of the film, and as the small JPG that is attached to the file.</summary>
    private static async Task<(string Full, string Attached, int Width, int Height)> PictureAsync(string ffmpeg, MediaWorkflow flow, string video, double seconds, int side, string work, CancellationToken ct)
    {
        string full = Path.Combine(work, "full.png"), attached = Path.Combine(work, "cover.jpg"), shot = Path.Combine(work, "shot.png");
        async Task Shot(double at, string png)
        {
            if (!await VideoCover.SaveFrameAsync(ffmpeg, video, at, png, ct)) throw new InvalidDataException("فریم ویدیو خوانده نشد؛ فایل خراب یا ناقص است.");
        }
        if (flow.Cover == 1 && seconds > 1)
        {
            double best = -1;
            foreach (double part in new[] { 0.08, 0.2, 0.35, 0.5, 0.65, 0.8 })
            {
                await Shot(seconds * part, shot);
                double lively = await Task.Run(() => Liveliness(shot), ct);
                if (lively <= best) continue;
                best = lively;
                File.Move(shot, full, true);
            }
        }
        else await Shot(flow.Cover == 2 ? flow.CoverSecond : 0, full);
        var (width, height) = VideoCover.SizeOf(full);
        if (flow.Cover == 3)
        {
            var fit = await ConverterService.RunFfmpegAsync(ffmpeg, VideoCover.FitArguments(flow.CoverImage, width, height, full), null, ct);
            if (!fit.Ok) throw new InvalidDataException("عکس کاور باز نشد: " + fit.Error);
        }
        var jpg = await ConverterService.RunFfmpegAsync(ffmpeg, ["-hide_banner", "-nostdin", "-y", "-i", full, "-vf",
            $"scale='min({side},iw)':'min({side},ih)':force_original_aspect_ratio=decrease,format=yuvj420p", "-q:v", "3", "-frames:v", "1", "-update", "1", attached], null, ct);
        if (!jpg.Ok) throw new InvalidDataException("کاور ساخته نشد: " + jpg.Error);
        return (full, attached, width, height);
    }

    private static double Liveliness(string png)
    {
        using var s = File.OpenRead(png);
        var frame = BitmapDecoder.Create(s, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad).Frames[0];
        double scale = Math.Min(1, 320.0 / frame.PixelWidth);
        return Views.VideoCoverWindow.Contrast(new TransformedBitmap(frame, new System.Windows.Media.ScaleTransform(scale, scale)));
    }

    /// <summary>
    /// A subtitle that is there already (perhaps corrected by the user) always wins. Otherwise the speech is written down
    /// and kept beside the video, where it can be corrected for another run.
    /// </summary>
    private static async Task<string?> SubtitleAsync(string ffmpeg, string file, IReadOnlyList<string> inputs, int videos, MediaStreams streams, string work,
        Action<double> report, List<string> notes, CancellationToken ct)
    {
        if (SubtitleTools.FindFor(file, inputs.ToList(), videos) is { } ready) return ready;
        if (!streams.HasAudio) { notes.Add($"«{Path.GetFileName(file)}» صدا ندارد و بدون زیرنویس ماند"); return null; }
        if (!AutoSubtitle.Installed) throw new InvalidDataException("بستهٔ گفتار فارسی نصب نیست.");
        string pcm = Path.Combine(work, "sound.pcm");
        var (ok, error) = await AutoSubtitle.ExtractAsync(ffmpeg, file, pcm, f => report(f * 0.2), ct, streams.DurationSeconds);
        if (!ok) throw new InvalidDataException("صدای ویدیو خوانده نشد: " + error);
        var cues = await Task.Run(() =>
        {
            using var sound = File.OpenRead(pcm);
            return AutoSubtitle.BuildCues(AutoSubtitle.Listen(sound, f => report(0.2 + f * 0.8), ct));
        }, ct);
        File.Delete(pcm);
        if (cues.Count == 0) { notes.Add($"در «{Path.GetFileName(file)}» گفتار فارسی شنیده نشد و بدون زیرنویس ماند"); return null; }
        string srt = ConverterService.GetUniquePath(Path.ChangeExtension(file, ".srt"));
        await File.WriteAllTextAsync(srt, AutoSubtitle.ToSrt(cues), new System.Text.UTF8Encoding(true), ct);
        notes.Add("متن زیرنویس کنار فیلم اصلی ذخیره شد؛ اگر اشتباهی دارد اصلاحش کنید و دوباره اجرا کنید");
        return srt;
    }
}
