using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;

namespace Shamsa.Services;

/// <summary>
/// Measures how small a file will really get instead of guessing: pictures and documents are compressed once into a
/// temporary file, videos and sounds are encoded in short pieces spread over the file, with exactly the arguments the
/// real run will use. <see cref="ConverterService.EstimateCompressedOutput"/> stays the instant first guess.
/// </summary>
public static class CompressionEstimator
{
    private const double SegmentSeconds = 2, AudioSegmentSeconds = 10;
    private const double WholeVideoSeconds = 6, WholeAudioSeconds = 45;
    private const long MaxDocumentBytes = 60L << 20, MaxWholeZipBytes = 12L << 20;
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(12);

    // Middle first, then outwards: whenever the time is up, the pieces already done cover the whole file.
    private static readonly double[] Positions = { 0.5, 0.17, 0.83, 0.34, 0.67, 0.06, 0.93, 0.42, 0.58, 0.25, 0.75 };

    private static readonly ConcurrentDictionary<string, CompressionEstimate> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly SemaphoreSlim Gate = new(2, 2);
    private static readonly SemaphoreSlim VideoGate = new(1, 1); // one video already uses every core

    /// <summary>File identity and every setting that changes the output; an edited file or setting is measured again.</summary>
    internal static string Key(string path, CompressionSettings o)
    {
        var fi = new FileInfo(path);
        bool gpu = SettingsService.Current.HardwareEncoding && FileKinds.IsVideo(path);
        return string.Join("|", path, fi.Exists ? fi.Length : 0, fi.Exists ? fi.LastWriteTimeUtc.Ticks : 0, o.QualityPercent, o.ResolutionMode, o.ImageFormatMode,
            o.TargetVideoSizeMb, o.VideoCodec, o.AudioFormatMode, o.AudioKbps, o.DocumentLevel, o.AspectMode, o.LimitAudio, gpu);
    }

    public static bool TryGetCached(string path, CompressionSettings opts, out CompressionEstimate estimate)
    {
        try { return Cache.TryGetValue(Key(path, opts), out estimate); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { estimate = default; return false; }
    }

    /// <summary>
    /// The measured size, or the instant guess when measuring is not possible (no FFmpeg, unreadable file).
    /// </summary>
    public static async Task<CompressionEstimate> MeasureAsync(string path, CompressionSettings settings, CancellationToken ct = default)
    {
        string key = Key(path, settings);
        if (Cache.TryGetValue(key, out var hit)) return hit;

        var opts = settings.Clone();
        var kind = FileKinds.Of(path);
        var meta = await Task.Run(() => MediaProbeService.GetMediaMeta(path), ct);
        var guess = ConverterService.EstimateCompressedOutput(path, meta, opts);
        if (guess.OrigBytes <= 0 || kind == FileKind.Folder || !ConverterService.IsSupported(path, "compress")) return guess;

        var gate = kind == FileKind.Video ? VideoGate : Gate;
        await gate.WaitAsync(ct);
        try
        {
            if (Cache.TryGetValue(key, out hit)) return hit;
            string? ffmpeg = FfmpegManager.GetFfmpegPath();
            (long Bytes, bool Exact)? measured = null;
            if (kind is FileKind.Video or FileKind.Audio or FileKind.Image && ffmpeg == null) return guess;
            if (kind == FileKind.Image) measured = await WholeImageAsync(ffmpeg!, path, opts, meta, ct);
            else if (kind is FileKind.Video or FileKind.Audio)
            {
                var streams = await FfmpegProbe.ProbeAsync(ffmpeg!, path, ct);
                double duration = streams.DurationSeconds > 0 ? streams.DurationSeconds : meta.DurationSeconds;
                meta = meta with { DurationSeconds = duration };
                if (kind == FileKind.Video)
                {
                    if (SettingsService.Current.HardwareEncoding) opts.HardwareEncoder = await HardwareEncoders.ChooseAsync(ffmpeg!, opts.VideoCodec == 1, ct);
                    var plan = ConverterService.PlanVideo(opts, meta, streams);
                    guess = ConverterService.EstimateCompressedOutput(path, meta, opts, streams);
                    if (plan.VideoKbps > 0) measured = (guess.EstimatedBytes, false); // the size is the setting here, not the outcome
                }
                measured ??= duration > 0.05 ? await SampleAsync(ffmpeg!, path, opts, meta, streams, kind, ct) : null;
            }
            else measured = await Task.Run(() => Document(path, opts, ct), ct);

            if (measured is not { Bytes: > 0 } m) return guess;
            var result = guess with { EstimatedBytes = m.Bytes, Measured = true, Exact = m.Exact };
            if (Cache.Count > 2000) Cache.Clear();
            Cache[key] = result;
            return result;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            AppLog.Warn($"Size measurement of {Path.GetFileName(path)}: {ex.Message}");
            return guess;
        }
        finally { gate.Release(); }
    }

    private static string TempFile(string extension)
    {
        string dir = Path.Combine(Path.GetTempPath(), "Negarkhaneh", "measure");
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, Guid.NewGuid().ToString("N") + extension);
    }

    private static async Task<(long, bool)?> WholeImageAsync(string ffmpeg, string path, CompressionSettings opts, MediaMeta meta, CancellationToken ct)
    {
        string temp = TempFile(ConverterService.GetOutputSpec(path, "compress", opts).Extension);
        try
        {
            var (ok, _) = await ConverterService.RunFfmpegAsync(ffmpeg, ConverterService.BuildArguments("compress", path, temp, opts, meta), null, ct);
            return ok && File.Exists(temp) ? (new FileInfo(temp).Length, true) : null;
        }
        finally { Delete(temp); }
    }

    private static (long, bool)? Document(string path, CompressionSettings opts, CancellationToken ct)
    {
        long size = new FileInfo(path).Length;
        bool pdf = DocumentTools.IsPdf(path), office = DocumentTools.IsOffice(path);
        if (pdf || office)
        {
            if (size > MaxDocumentBytes) return null;
            string temp = TempFile(Path.GetExtension(path));
            try
            {
                var r = pdf ? DocumentTools.CompressPdf(path, temp, opts.DocumentLevel, ct) : DocumentTools.CompressOffice(path, temp, opts.DocumentLevel, ct);
                return r.Success && File.Exists(temp) ? (new FileInfo(temp).Length, true) : null;
            }
            finally { Delete(temp); }
        }

        // Anything else becomes a ZIP: deflate it in memory, or evenly spread pieces of a large file.
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
        bool whole = size <= MaxWholeZipBytes;
        int pieces = whole ? 1 : 12;
        int length = whole ? (int)size : 1 << 20;
        var buffer = new byte[length];
        long read = 0, packed = 0;
        for (int i = 0; i < pieces; i++)
        {
            ct.ThrowIfCancellationRequested();
            input.Position = whole ? 0 : (size - length) * i / (pieces - 1);
            int n = input.ReadAtLeast(buffer, length, throwOnEndOfStream: false);
            using var counter = new CountingStream();
            using (var deflate = new DeflateStream(counter, CompressionLevel.SmallestSize, leaveOpen: true)) deflate.Write(buffer, 0, n);
            read += n;
            packed += counter.Count;
        }
        if (read == 0) return null;
        int headers = 2 * System.Text.Encoding.UTF8.GetByteCount(Path.GetFileName(path)) + 120;
        return ((long)((double)packed / read * size) + headers, whole);
    }

    // ------------------------------------------------------------------ video and audio pieces

    private readonly record struct Piece(double Seconds, long VideoBytes, long FirstKeyBytes, int VideoPackets, long AudioBytes, int AudioPackets)
    {
        /// <summary>
        /// Bytes per second as part of a long file. Every piece must start with a full picture, but the real run only
        /// needs one about every 250 frames, so that picture is spread over the usual distance.
        /// </summary>
        public double Rate => VideoPackets == 0
            ? AudioBytes / Seconds
            : (VideoBytes - FirstKeyBytes) / Seconds + FirstKeyBytes / Math.Max(Seconds, 250.0 * Seconds / VideoPackets) + AudioBytes / Seconds;
    }

    private static async Task<(long, bool)?> SampleAsync(string ffmpeg, string path, CompressionSettings opts, MediaMeta meta, MediaStreams streams, FileKind kind, CancellationToken ct)
    {
        double duration = meta.DurationSeconds;
        bool video = kind == FileKind.Video;
        double length = video ? SegmentSeconds : AudioSegmentSeconds;
        string outExt = ConverterService.GetOutputSpec(path, "compress", opts).Extension;

        List<string> Encode(double? start)
        {
            var args = ConverterService.BuildArguments("compress", path, "out" + outExt, opts, meta, streams);
            args.RemoveRange(args.Count - 4, 4); // -progress pipe:1 -nostats <output>
            int fast = args.IndexOf("-movflags");
            if (fast >= 0) args.RemoveRange(fast, 2);
            if (start is { } s) args.InsertRange(args.IndexOf("-i"), Range(s, length));
            args.AddRange(new[] { "-f", "framecrc", "-" });
            return args;
        }

        if (duration <= (video ? WholeVideoSeconds : WholeAudioSeconds))
        {
            var all = await PacketsAsync(ffmpeg, Encode(null), duration, ct);
            return all is { } a ? (a.VideoBytes + a.AudioBytes + Overhead(a.VideoPackets, a.AudioPackets), false) : null;
        }

        int wanted = video ? Math.Clamp((int)(duration / 20), 4, Positions.Length) : 4;
        var clock = Stopwatch.StartNew();
        double outRate = 0, sourceRate = 0, packetRateV = 0, packetRateA = 0;
        int done = 0;
        foreach (double at in Positions.Take(wanted))
        {
            if (done >= 2 && clock.Elapsed > Budget) break;
            double start = at * (duration - length);
            var piece = await PacketsAsync(ffmpeg, Encode(start), length, ct);
            if (piece is not { } p) continue;
            outRate += p.Rate;
            packetRateV += p.VideoPackets / length;
            packetRateA += p.AudioPackets / length;
            if (video)
            {
                // How busy was this piece in the original? Copying packets costs almost nothing.
                var copy = new List<string> { "-hide_banner", "-nostdin" };
                copy.AddRange(Range(start, length));
                copy.AddRange(new[] { "-i", path, "-map", "0:v:0", "-map", "0:a?", "-c", "copy", "-f", "framecrc", "-" });
                if (await PacketsAsync(ffmpeg, copy, length, ct, onlyInside: true) is { } s) sourceRate += (s.VideoBytes + s.AudioBytes) / length;
            }
            done++;
        }
        if (done == 0) return null;

        double mean = outRate / done * duration;
        if (video && sourceRate > 0)
        {
            // The pieces may have been busier or calmer than the whole file; the original's own size tells by how much.
            double typical = meta.SizeBytes / duration / (sourceRate / done);
            mean *= Math.Clamp(typical, 0.5, 2.0);
        }
        return ((long)mean + Overhead((int)(packetRateV / done * duration), (int)(packetRateA / done * duration)), false);
    }

    private static string[] Range(double start, double length) =>
        new[] { "-ss", start.ToString("0.###", CultureInfo.InvariantCulture), "-t", length.ToString("0.###", CultureInfo.InvariantCulture) };

    /// <summary>MP4 keeps a small index entry for every packet.</summary>
    private static long Overhead(int videoPackets, int audioPackets) => 2000 + videoPackets * 12L + audioPackets * 5L;

    /// <summary>Runs FFmpeg with the framecrc muxer, which prints one line per encoded packet, and adds up the sizes.</summary>
    private static async Task<Piece?> PacketsAsync(string ffmpeg, List<string> args, double seconds, CancellationToken ct, bool onlyInside = false)
    {
        var psi = new ProcessStartInfo(ffmpeg) { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi);
        if (p == null) return null;
        try { p.PriorityClass = ProcessPriorityClass.BelowNormal; } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        using var kill = ct.Register(() => { try { p.Kill(true); } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { } });
        _ = p.StandardError.ReadToEndAsync(CancellationToken.None);

        var video = new HashSet<string>();
        var tick = new Dictionary<string, double>();
        long videoBytes = 0, firstKey = 0, audioBytes = 0;
        int videoPackets = 0, audioPackets = 0;
        while (await p.StandardOutput.ReadLineAsync(CancellationToken.None) is { } line)
        {
            if (line.StartsWith('#'))
            {
                // "#media_type 0: video", "#tb 0: 1/30"
                var head = line.Split(new[] { ' ', ':' }, StringSplitOptions.RemoveEmptyEntries);
                if (head.Length < 3) continue;
                if (head[0] == "#media_type" && head[2] == "video") video.Add(head[1]);
                if (head[0] == "#tb" && head[2].Split('/') is [var n, var d] && double.TryParse(n, NumberStyles.Float, CultureInfo.InvariantCulture, out var num)
                    && double.TryParse(d, NumberStyles.Float, CultureInfo.InvariantCulture, out var den) && den > 0) tick[head[1]] = num / den;
                continue;
            }
            // stream, dts, pts, duration, size, crc[, F=flags]…  (no F= means a key frame)
            var f = line.Split(',', StringSplitOptions.TrimEntries);
            if (f.Length < 6 || !long.TryParse(f[2], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long pts) || !long.TryParse(f[4], out long size)) continue;
            if (onlyInside && tick.TryGetValue(f[0], out double unit) && (pts * unit < 0 || pts * unit >= seconds)) continue;
            if (video.Contains(f[0]))
            {
                if (videoPackets++ == 0) firstKey = size;
                videoBytes += size;
            }
            else { audioPackets++; audioBytes += size; }
        }
        await p.WaitForExitAsync(CancellationToken.None);
        ct.ThrowIfCancellationRequested();
        return p.ExitCode == 0 && videoPackets + audioPackets > 0 ? new Piece(seconds, videoBytes, firstKey, videoPackets, audioBytes, audioPackets) : null;
    }

    private static void Delete(string file)
    {
        try { File.Delete(file); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private sealed class CountingStream : Stream
    {
        public long Count { get; private set; }
        public override void Write(byte[] buffer, int offset, int count) => Count += count;
        public override void Write(ReadOnlySpan<byte> buffer) => Count += buffer.Length;
        public override void Flush() { }
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => Count;
        public override long Position { get => Count; set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
