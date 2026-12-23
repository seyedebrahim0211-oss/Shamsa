using System.Globalization;
using System.Text;
using System.Text.Json;
using Shamsa.Desktop.Voice;

namespace Shamsa.Services;

public readonly record struct SpokenWord(string Text, double Start, double End, double Confidence);

/// <summary>One line of a subtitle. Confidence: how sure the recogniser was (0..1).</summary>
public sealed class SubtitleCue
{
    public double Start { get; set; }
    public double End { get; set; }
    public string Text { get; set; } = "";
    public double Confidence { get; set; } = 1;
}

/// <summary>Persian subtitles from the sound of a video, made on this PC: nothing is sent anywhere.</summary>
public static class AutoSubtitle
{
    public const int SampleRate = 16000;
    private const int MaxChars = 60, GoodChars = 28;
    private const double MaxSeconds = 5.5, LongPause = 0.65, ShortPause = 0.28, MinSeconds = 0.9;

    public static bool Installed => VoiceEngine.Installed;
    public static Task InstallAsync() => VoiceEngine.InstallAsync();

    /// <summary>Lines break where the speaker pauses, and before they get too long to read.</summary>
    public static List<SubtitleCue> BuildCues(IEnumerable<SpokenWord> spoken)
    {
        var cues = new List<SubtitleCue>();
        var line = new List<SpokenWord>();
        void Close()
        {
            if (line.Count == 0) return;
            cues.Add(new SubtitleCue { Start = line[0].Start, End = line[^1].End, Text = string.Join(' ', line.Select(w => w.Text)), Confidence = line.Average(w => w.Confidence) });
            line.Clear();
        }
        foreach (var w in spoken.Where(w => w.Text is { Length: > 0 } and not "[unk]"))
        {
            if (line.Count > 0)
            {
                int length = line.Sum(x => x.Text.Length + 1);
                double pause = w.Start - line[^1].End;
                if (pause >= LongPause || length + w.Text.Length > MaxChars || w.End - line[0].Start > MaxSeconds || (pause >= ShortPause && length >= GoodChars)) Close();
            }
            line.Add(w);
        }
        Close();
        // Stay a moment longer on the screen, but never into the next line.
        for (int i = 0; i < cues.Count; i++)
        {
            double next = i + 1 < cues.Count ? cues[i + 1].Start - 0.04 : double.MaxValue;
            cues[i].End = Math.Max(cues[i].End, Math.Min(next, Math.Max(cues[i].End + 0.35, cues[i].Start + MinSeconds)));
        }
        return cues;
    }

    private static string Time(double s)
    {
        var t = TimeSpan.FromMilliseconds(Math.Round(Math.Max(0, s) * 1000));
        return string.Create(CultureInfo.InvariantCulture, $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00},{t.Milliseconds:000}");
    }

    public static string ToSrt(IEnumerable<SubtitleCue> cues)
    {
        var srt = new StringBuilder();
        int n = 0;
        foreach (var c in cues)
        {
            // An empty line would end the entry.
            string text = string.Join("\r\n", c.Text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0));
            if (text.Length > 0) srt.Append(++n).Append("\r\n").Append(Time(c.Start)).Append(" --> ").Append(Time(c.End)).Append("\r\n").Append(text).Append("\r\n\r\n");
        }
        return srt.ToString();
    }

    /// <summary>Speech of the first sound track as 16 kHz mono samples.</summary>
    internal static Task<(bool Ok, string Error)> ExtractAsync(string ffmpeg, string video, string pcm, Action<double>? report, CancellationToken ct, double seconds) =>
        ConverterService.RunFfmpegAsync(ffmpeg, ["-hide_banner", "-nostdin", "-y", "-i", video, "-map", "0:a:0", "-vn", "-af", "highpass=f=80,dynaudnorm", "-ac", "1", "-ar", "16000", "-f", "s16le",
            "-progress", "pipe:1", "-nostats", pcm], report, ct, seconds);

    internal static List<SpokenWord> Listen(Stream pcm, Action<double>? report, CancellationToken ct)
    {
        using var rec = VoiceEngine.Recognizer();
        var words = new List<SpokenWord>();
        var buffer = new byte[SampleRate / 2]; // a quarter of a second
        long total = Math.Max(1, pcm.Length), read = 0;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            int n = pcm.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
            if (n == 0) break;
            read += n;
            if (rec.AcceptWaveform(buffer, n)) { Read(rec.Result(), words); report?.Invoke(read / (double)total); }
        }
        Read(rec.FinalResult(), words);
        return words;
    }

    internal static void Read(string json, List<SpokenWord> words)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("result", out var list)) return;
        foreach (var w in list.EnumerateArray())
            words.Add(new SpokenWord(w.GetProperty("word").GetString() ?? "", w.GetProperty("start").GetDouble(), w.GetProperty("end").GetDouble(), w.GetProperty("conf").GetDouble()));
    }
}
