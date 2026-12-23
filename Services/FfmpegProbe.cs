using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Shamsa.Services;

/// <summary>Streams of a media file as reported by <c>ffmpeg -i</c> (works without ffprobe.exe).</summary>
public sealed record MediaStreams(
    double DurationSeconds,
    string? VideoCodec,
    string? AudioCodec,
    int Width,
    int Height)
{
    public bool HasVideo => VideoCodec != null;
    public bool HasAudio => AudioCodec != null;
    /// <summary>Frames per second, 0 when unknown.</summary>
    public double Fps { get; init; }
    public static readonly MediaStreams Empty = new(0, null, null, 0, 0);
}

public static class FfmpegProbe
{
    private static readonly Regex DurationRx = new(@"Duration:\s*(\d+):(\d+):(\d+(?:\.\d+)?)", RegexOptions.Compiled);
    private static readonly Regex StreamRx = new(@"Stream #\d+:\d+[^:]*:\s*(Video|Audio):\s*([A-Za-z0-9_]+)", RegexOptions.Compiled);
    private static readonly Regex FpsRx = new(@",\s*(\d+(?:\.\d+)?)\s*fps\b", RegexOptions.Compiled);
    private static readonly Regex SizeRx = new(@",\s*(\d{2,5})x(\d{2,5})[\s,\[]", RegexOptions.Compiled);

    /// <summary>Parses the stream summary ffmpeg prints to stderr. Cover art ("attached pic") is not a video stream.</summary>
    public static MediaStreams Parse(string stderr)
    {
        if (string.IsNullOrEmpty(stderr)) return MediaStreams.Empty;
        double duration = 0;
        var d = DurationRx.Match(stderr);
        if (d.Success)
        {
            duration = int.Parse(d.Groups[1].Value, CultureInfo.InvariantCulture) * 3600
                       + int.Parse(d.Groups[2].Value, CultureInfo.InvariantCulture) * 60
                       + double.Parse(d.Groups[3].Value, CultureInfo.InvariantCulture);
        }

        string? video = null, audio = null;
        int w = 0, h = 0;
        double fps = 0;
        foreach (var line in stderr.Split('\n'))
        {
            var m = StreamRx.Match(line);
            if (!m.Success) continue;
            string codec = m.Groups[2].Value.ToLowerInvariant();
            if (m.Groups[1].Value == "Video")
            {
                if (video != null || line.Contains("(attached pic)", StringComparison.OrdinalIgnoreCase)) continue;
                video = codec;
                if (FpsRx.Match(line) is { Success: true } f) fps = double.Parse(f.Groups[1].Value, CultureInfo.InvariantCulture);
                var s = SizeRx.Match(line + " ");
                if (s.Success)
                {
                    w = int.Parse(s.Groups[1].Value, CultureInfo.InvariantCulture);
                    h = int.Parse(s.Groups[2].Value, CultureInfo.InvariantCulture);
                }
            }
            else if (audio == null)
            {
                audio = codec;
            }
        }
        return new MediaStreams(duration, video, audio, w, h) { Fps = fps };
    }

    public static async Task<MediaStreams> ProbeAsync(string ffmpegPath, string file, CancellationToken ct = default)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = ffmpegPath,
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardError = true,
                RedirectStandardOutput = true
            };
            foreach (var a in new[] { "-hide_banner", "-nostdin", "-i", file }) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            if (p == null) return MediaStreams.Empty;
            var errTask = p.StandardError.ReadToEndAsync(ct);
            _ = p.StandardOutput.ReadToEndAsync(ct);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            try { await p.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException)
            {
                try { p.Kill(entireProcessTree: true); } catch { }
                if (ct.IsCancellationRequested) throw;
            }
            return Parse(await errTask);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            AppLog.Warn($"Probe failed for {file}: {ex.Message}");
            return MediaStreams.Empty;
        }
    }
}
