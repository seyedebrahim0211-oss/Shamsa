using System.Diagnostics;
using System.Globalization;
using System.Resources;
using System.Text;

namespace Shamsa.Services;

/// <summary>Vazirmatn copied out of the app resources so FFmpeg (libass / drawtext) can shape Persian text.</summary>
public static class FontAssets
{
    private static readonly object Gate = new();
    public static string FontsDir => Path.Combine(AppPaths.DataDir, "fonts");
    public static string RegularFont => Path.Combine(FontsDir, "Vazirmatn-Regular.ttf");
    public static string BoldFont => Path.Combine(FontsDir, "Vazirmatn-Bold.ttf");

    /// <summary>Returns the folder holding the Vazirmatn TTFs (extracted once), or null if they could not be written.</summary>
    public static string? EnsureFontsDir()
    {
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(FontsDir);
                foreach (var name in new[] { "Vazirmatn-Regular.ttf", "Vazirmatn-Bold.ttf" })
                {
                    string target = Path.Combine(FontsDir, name);
                    if (File.Exists(target) && new FileInfo(target).Length > 10_000) continue;
                    using var src = OpenResource("assets/fonts/" + name.ToLowerInvariant());
                    if (src == null) return null;
                    using var dst = File.Create(target);
                    src.CopyTo(dst);
                }
                return FontsDir;
            }
            catch (Exception ex)
            {
                AppLog.Warn("Extracting fonts failed: " + ex.Message);
                return null;
            }
        }
    }

    /// <summary>Reads a WPF &lt;Resource&gt; straight from Shamsa.g.resources (works without a running Application).</summary>
    private static Stream? OpenResource(string key)
    {
        var asm = typeof(FontAssets).Assembly;
        var rm = new ResourceManager(asm.GetName().Name + ".g", asm);
        return rm.GetStream(key, CultureInfo.InvariantCulture);
    }
}

/// <summary>Subtitle files: finding them next to a video and fixing Persian encodings before FFmpeg reads them.</summary>
public static class SubtitleTools
{
    public static readonly string[] Extensions = { ".srt", ".ass", ".ssa", ".vtt" };

    static SubtitleTools()
    {
        try { Encoding.RegisterProvider(CodePagesEncodingProvider.Instance); } catch { }
    }

    public static bool IsSubtitle(string path) =>
        Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The subtitle for a video: a dropped subtitle with the same name, the only dropped subtitle when one video
    /// was dropped, or a file beside the video (name.srt, name.fa.srt, name.per.srt …).
    /// </summary>
    public static string? FindFor(string video, IReadOnlyCollection<string> dropped, int videoCount)
    {
        string baseName = Path.GetFileNameWithoutExtension(video);
        var subs = dropped.Where(f => File.Exists(f) && IsSubtitle(f)).ToList();
        var sameName = subs.FirstOrDefault(s => Path.GetFileNameWithoutExtension(s).StartsWith(baseName, StringComparison.OrdinalIgnoreCase));
        if (sameName != null) return sameName;
        if (videoCount == 1 && subs.Count > 0) return subs[0];
        return FindSidecar(video);
    }

    public static string? FindSidecar(string video)
    {
        try
        {
            string dir = Path.GetDirectoryName(video)!;
            string baseName = Path.GetFileNameWithoutExtension(video);
            foreach (var suffix in new[] { "", ".fa", ".per", ".fas", ".persian", ".farsi" })
                foreach (var ext in Extensions)
                {
                    string candidate = Path.Combine(dir, baseName + suffix + ext);
                    if (File.Exists(candidate)) return candidate;
                }
        }
        catch { }
        return null;
    }

    /// <summary>
    /// Decodes a subtitle as UTF-8 (BOM or valid bytes), otherwise as Windows-1256, the encoding most
    /// Persian/Arabic SRT files use — read as UTF-8 they turn into "Ø³Ù„Ø§Ù…".
    /// </summary>
    public static string ReadText(byte[] bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE) return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF) return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            // Windows-1256 has no Persian ی/ک, so such files carry Arabic ي/ك, which render oddly in Persian text.
            return Encoding.GetEncoding(1256).GetString(bytes).Replace('\u064A', '\u06CC').Replace('\u0643', '\u06A9');
        }
    }

    /// <summary>Writes a UTF-8 copy named sub.&lt;ext&gt; into <paramref name="workDir"/> and returns its file name.</summary>
    public static string PrepareUtf8Copy(string subtitle, string workDir)
    {
        Directory.CreateDirectory(workDir);
        string ext = Path.GetExtension(subtitle).ToLowerInvariant();
        if (ext == ".ssa") ext = ".ass";
        string name = "sub" + ext;
        string text = ReadText(File.ReadAllBytes(subtitle));
        File.WriteAllText(Path.Combine(workDir, name), text, new UTF8Encoding(false));
        return name;
    }

    /// <summary>libass force_style for burned-in subtitles (colour in ASS &amp;HBBGGRR order).</summary>
    public static string ForceStyle(string preset, int fontSize, string colorHex)
    {
        string c = colorHex.TrimStart('#');
        if (c.Length != 6) c = "FFFFFF";
        string assColor = "&H00" + c[4..6] + c[2..4] + c[0..2];
        int size = preset == "big" ? (int)Math.Round(fontSize * 1.35) : fontSize;
        var parts = new List<string>
        {
            "FontName=Vazirmatn", "FontSize=" + size.ToString(CultureInfo.InvariantCulture),
            "PrimaryColour=" + assColor, "Bold=1", "MarginV=" + (preset == "top" ? "18" : "26")
        };
        if (preset == "box") parts.AddRange(new[] { "BorderStyle=3", "Outline=6", "Shadow=0", "BackColour=&H80000000", "OutlineColour=&H80000000" });
        else parts.AddRange(new[] { "BorderStyle=1", "Outline=1.6", "Shadow=0.6", "OutlineColour=&H00000000" });
        if (preset == "top") parts.Add("Alignment=8");
        return string.Join(",", parts);
    }
}

/// <summary>
/// GPU video encoders (NVIDIA NVENC, Intel Quick Sync, AMD AMF). An encoder counts as available only after a
/// short real test encode succeeds — FFmpeg lists all of them even without the hardware or driver.
/// </summary>
public static class HardwareEncoders
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static string? _probedFor;
    private static HashSet<string> _available = new();

    public static IReadOnlyCollection<string> Available => _available;

    public static async Task<string?> ChooseAsync(string ffmpeg, bool hevc, CancellationToken ct = default)
    {
        await EnsureProbedAsync(ffmpeg, ct);
        string codec = hevc ? "hevc" : "h264";
        foreach (var vendor in new[] { "nvenc", "qsv", "amf" })
            if (_available.Contains($"{codec}_{vendor}")) return $"{codec}_{vendor}";
        return null;
    }

    public static async Task EnsureProbedAsync(string ffmpeg, CancellationToken ct = default)
    {
        if (_probedFor == ffmpeg) return;
        await Gate.WaitAsync(ct);
        try
        {
            if (_probedFor == ffmpeg) return;
            var names = new[] { "h264_nvenc", "hevc_nvenc", "h264_qsv", "hevc_qsv", "h264_amf", "hevc_amf" };
            var results = await Task.WhenAll(names.Select(n => TestAsync(ffmpeg, n, ct)));
            _available = names.Where((_, i) => results[i]).ToHashSet();
            _probedFor = ffmpeg;
            AppLog.Info("GPU encoders: " + (_available.Count == 0 ? "none" : string.Join(", ", _available)));
        }
        finally { Gate.Release(); }
    }

    private static async Task<bool> TestAsync(string ffmpeg, string encoder, CancellationToken ct)
    {
        try
        {
            var psi = new ProcessStartInfo { FileName = ffmpeg, CreateNoWindow = true, UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true };
            foreach (var a in new[] { "-hide_banner", "-nostdin", "-f", "lavfi", "-i", "color=c=black:s=256x256:r=25", "-frames:v", "8",
                                      "-pix_fmt", encoder.EndsWith("nvenc") ? "yuv420p" : "nv12", "-c:v", encoder, "-f", "null", "-" })
                psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            if (p == null) return false;
            _ = p.StandardError.ReadToEndAsync();
            _ = p.StandardOutput.ReadToEndAsync();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(12));
            try { await p.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException) { try { p.Kill(true); } catch { } return false; }
            return p.ExitCode == 0;
        }
        catch { return false; }
    }

    /// <summary>Encoder arguments for constant quality (crf &gt; 0) or a bitrate target (kbps &gt; 0).</summary>
    public static List<string> Args(string encoder, int crf, long kbps)
    {
        var a = new List<string> { "-c:v", encoder };
        string q = Math.Clamp(crf + 1, 16, 45).ToString(CultureInfo.InvariantCulture);
        if (encoder.EndsWith("nvenc"))
        {
            a.AddRange(new[] { "-preset", "p5", "-tune", "hq", "-pix_fmt", "yuv420p" });
            a.AddRange(kbps > 0
                ? new[] { "-rc", "vbr", "-b:v", $"{kbps}k", "-maxrate", $"{(long)(kbps * 1.35)}k", "-bufsize", $"{kbps * 2}k" }
                : new[] { "-rc", "vbr", "-cq", q, "-b:v", "0" });
        }
        else if (encoder.EndsWith("qsv"))
        {
            a.AddRange(new[] { "-preset", "medium", "-pix_fmt", "nv12" });
            a.AddRange(kbps > 0
                ? new[] { "-b:v", $"{kbps}k", "-maxrate", $"{(long)(kbps * 1.35)}k", "-bufsize", $"{kbps * 2}k" }
                : new[] { "-global_quality", q });
        }
        else // amf
        {
            a.AddRange(new[] { "-quality", "quality", "-pix_fmt", "nv12" });
            string qp = Math.Clamp(crf, 16, 45).ToString(CultureInfo.InvariantCulture);
            a.AddRange(kbps > 0
                ? new[] { "-rc", "vbr_peak", "-b:v", $"{kbps}k", "-maxrate", $"{(long)(kbps * 1.35)}k" }
                : new[] { "-rc", "cqp", "-qp_i", qp, "-qp_p", qp, "-qp_b", qp });
        }
        if (encoder.StartsWith("hevc")) a.AddRange(new[] { "-tag:v", "hvc1" });
        return a;
    }
}
