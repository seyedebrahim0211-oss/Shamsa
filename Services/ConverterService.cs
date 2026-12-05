using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Text.RegularExpressions;
using Microsoft.VisualBasic.FileIO;

namespace Shamsa.Services;

public record ConversionResult(
    bool Success,
    string Message,
    IReadOnlyList<string> Outputs,
    IReadOnlyDictionary<string, string>? OutputByInput = null);

public record ConversionProgress(int FileIndex, int FileCount, string FileName, double Fraction)
{
    public double Overall => FileCount == 0 ? 0 : Math.Clamp((FileIndex + Fraction) / FileCount, 0, 1);
}

public readonly record struct CompressionEstimate(
    int OrigWidth,
    int OrigHeight,
    int OutWidth,
    int OutHeight,
    long OrigBytes,
    long EstimatedBytes,
    string OutputExtension);

/// <summary>Range to keep (or remove) from a video or audio file.</summary>
public sealed record TrimRequest(double Start, double End, bool Precise, bool RemoveSelection = false, bool FadeAudio = false);

/// <summary>
/// File conversion (FFmpeg), smart compression for every file type, quick edits and archiving.
/// An action is a verb with an optional preset after a colon, e.g. <c>compress:v720</c> or <c>resize:half</c>.
/// </summary>
public sealed class ConverterService
{
    /// <summary>Actions offered in the dashboard converter list.</summary>
    public static readonly string[] ConvertActions = { "compress", "mp4", "mp3", "wav", "m4a", "gif", "webp", "png", "jpg", "pdf" };

    public static readonly IReadOnlyDictionary<string, string> ActionLabels = new Dictionary<string, string>
    {
        ["compress"] = "کم‌حجم‌سازی هوشمند (همه فایل‌ها)",
        ["mp4"] = "MP4 (ویدیو)",
        ["mkv"] = "MKV (ویدیو، بدون افت)",
        ["mov"] = "MOV (ویدیو)",
        ["webm"] = "WEBM (ویدیو وب)",
        ["mp3"] = "MP3 (صدا)",
        ["wav"] = "WAV (صدای بدون افت)",
        ["m4a"] = "M4A (صدای AAC)",
        ["flac"] = "FLAC (صدای بدون افت)",
        ["opus"] = "OPUS (صدای کم‌حجم)",
        ["gif"] = "GIF (انیمیشن)",
        ["webp"] = "WEBP",
        ["png"] = "PNG (تصویر / فریم ویدیو)",
        ["jpg"] = "JPG (تصویر / فریم ویدیو)",
        ["bmp"] = "BMP (تصویر)",
        ["ico"] = "ICO (آیکون ویندوز)",
        ["avif"] = "AVIF (تصویر نسل جدید)",
        ["pdf"] = "PDF (ساخت از تصاویر)",
        ["zip"] = "ZIP (فشرده‌سازی یکجا)",
        ["zipeach"] = "ZIP جداگانه برای هر مورد",
        ["mute"] = "حذف صدای ویدیو",
        ["rotate"] = "چرخش ۹۰ درجه",
        ["gray"] = "سیاه و سفید",
        ["strip"] = "حذف اطلاعات EXIF و مکان",
        ["resize"] = "تغییر اندازه تصویر",
        ["normalize"] = "یکسان‌سازی بلندی صدا",
        ["silence"] = "حذف سکوت ابتدا و انتها",
        ["pdfmerge"] = "ادغام PDFها",
        ["pdfimages"] = "صفحات PDF به عکس",
        ["trim"] = "برش"
    };

    /// <summary>Labels for compression/resize presets used by the radial menu.</summary>
    public static readonly IReadOnlyDictionary<string, string> PresetLabels = new Dictionary<string, string>
    {
        ["smart"] = "هوشمند (تنظیمات شما)",
        ["v1080"] = "۱۰۸۰p",
        ["v720"] = "۷۲۰p",
        ["v480"] = "۴۸۰p",
        ["hevc"] = "H.265 (نصف حجم، هم‌کیفیت)",
        ["mb10"] = "حداکثر ۱۰ مگابایت",
        ["mb25"] = "حداکثر ۲۵ مگابایت",
        ["mb50"] = "حداکثر ۵۰ مگابایت",
        ["webp"] = "WEBP",
        ["jpg"] = "JPG",
        ["keep"] = "حفظ فرمت",
        ["px1920"] = "حداکثر ۱۹۲۰ پیکسل",
        ["px1280"] = "حداکثر ۱۲۸۰ پیکسل",
        ["px1024"] = "حداکثر ۱۰۲۴ پیکسل",
        ["px512"] = "حداکثر ۵۱۲ پیکسل",
        ["half"] = "نصف ابعاد",
        ["max"] = "حداکثر فشرده‌سازی",
        ["a128"] = "MP3 ۱۲۸",
        ["a64"] = "MP3 ۶۴ (گفتار)",
        ["aac96"] = "M4A ۹۶",
        ["opus48"] = "OPUS ۴۸ (کمترین حجم)",
        ["high"] = "کیفیت بالا",
        ["balanced"] = "متعادل",
        ["print"] = "کیفیت چاپ"
    };

    private static readonly HashSet<string> VideoContainersKept = new(StringComparer.OrdinalIgnoreCase) { ".mp4", ".mov", ".mkv", ".webm", ".m4v" };
    private static readonly HashSet<string> AudioExtensionsKept = new(StringComparer.OrdinalIgnoreCase) { ".mp3", ".m4a", ".aac", ".wav", ".flac", ".ogg", ".opus", ".wma", ".aiff" };
    private static readonly HashSet<string> ImageExtensionsKept = new(StringComparer.OrdinalIgnoreCase) { ".jpg", ".jpeg", ".png", ".webp", ".bmp", ".tif", ".tiff" };
    private static readonly HashSet<string> AlphaImageExtensions = new(StringComparer.OrdinalIgnoreCase) { ".png", ".webp", ".gif", ".ico", ".tif", ".tiff", ".avif", ".heic", ".heif", ".psd", ".svg" };

    public bool MoveOriginalsToRecycleBin
    {
        get => SettingsService.Current.MoveOriginalsToRecycleBin;
        set => SettingsService.Update(s => s.MoveOriginalsToRecycleBin = value);
    }

    // ------------------------------------------------------------------ action model

    public static (string Verb, string? Preset) ParseAction(string action)
    {
        action = (action ?? string.Empty).Trim().ToLowerInvariant();
        int colon = action.IndexOf(':');
        return colon < 0 ? (action, null) : (action[..colon], action[(colon + 1)..]);
    }

    /// <summary>True when the action produces one file from all inputs together.</summary>
    public static bool IsCombiningAction(string verb) => verb is "zip" or "pdfmerge" or "pdf";

    private static bool IsAnimatedCandidate(string ext) => ext is ".gif";

    public static bool IsSupported(string file, string action)
    {
        var (verb, _) = ParseAction(action);
        string ext = Path.GetExtension(file).ToLowerInvariant();
        var kind = FileKinds.FromExtension(ext);
        bool isGif = ext == ".gif";
        bool video = kind == FileKind.Video;
        bool audio = kind == FileKind.Audio;
        bool image = kind == FileKind.Image && ext is not ".svg" and not ".raw";
        return verb switch
        {
            "zip" or "zipeach" => true,
            "mp4" or "mov" or "webm" => video || isGif,
            "mkv" => video,
            "mp3" or "wav" or "m4a" or "flac" or "opus" => video || audio,
            "gif" => video,
            "webp" => image || video,
            "png" or "jpg" or "bmp" => image || video,
            "ico" or "avif" => image && !isGif,
            "pdf" => image,
            "compress" => IsCompressible(file, kind),
            "mute" => video,
            "rotate" => video || (image && !isGif),
            "gray" or "strip" or "resize" => image && !isGif,
            "normalize" or "silence" => audio,
            "pdfmerge" or "pdfimages" => ext == ".pdf",
            "trim" => video || audio,
            _ => false
        };
    }

    /// <summary>Everything can be made smaller except archives that are already compressed and folders.</summary>
    private static bool IsCompressible(string file, FileKind kind) => kind switch
    {
        FileKind.Video or FileKind.Audio => true,
        FileKind.Image => !Path.GetExtension(file).Equals(".svg", StringComparison.OrdinalIgnoreCase),
        FileKind.Archive or FileKind.Folder => false,
        _ => true
    };

    /// <summary>Compression inside folders only touches media and documents, never zips random files.</summary>
    private static bool IsCompressibleInFolder(string file)
    {
        var kind = FileKinds.FromExtension(Path.GetExtension(file));
        return kind is FileKind.Video or FileKind.Image or FileKind.Audio || DocumentTools.IsPdf(file) || DocumentTools.IsOffice(file);
    }

    public static bool IsApplicable(IEnumerable<string> items, string action)
    {
        var (verb, _) = ParseAction(action);
        var list = items as IList<string> ?? items.ToList();
        if (verb is "zip" or "zipeach" or "shelf" or "copypath") return list.Count > 0;
        if (verb == "pdfmerge") return list.Count(f => File.Exists(f) && DocumentTools.IsPdf(f)) >= 2;
        if (verb == "trim") return list.Count == 1 && File.Exists(list[0]) && IsSupported(list[0], verb);
        return list.Any(i => File.Exists(i) ? IsSupported(i, action) : Directory.Exists(i) && verb != "pdf");
    }

    public static List<string> ExpandInputs(IEnumerable<string> items, string action)
    {
        var (verb, _) = ParseAction(action);
        var result = new List<string>();
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System };
        foreach (var item in items)
        {
            if (File.Exists(item))
            {
                if (IsSupported(item, action)) result.Add(item);
            }
            else if (Directory.Exists(item))
            {
                try
                {
                    result.AddRange(Directory.EnumerateFiles(item, "*", options)
                        .Where(f => IsSupported(f, action) && (verb != "compress" || IsCompressibleInFolder(f)))
                        .OrderBy(f => f, NaturalStringComparer.Instance));
                }
                catch (Exception ex)
                {
                    AppLog.Warn($"Could not enumerate {item}: {ex.Message}");
                }
            }
        }
        return result.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Applies a radial-menu preset on top of the user's saved compression settings.</summary>
    public static CompressionSettings ApplyPreset(CompressionSettings baseline, string? preset)
    {
        var o = baseline.Clone();
        switch (preset)
        {
            case null or "" or "smart": break;
            // video
            case "v1080": o.ResolutionMode = 1; o.QualityPercent = 74; o.TargetVideoSizeMb = 0; break;
            case "v720": o.ResolutionMode = 2; o.QualityPercent = 68; o.TargetVideoSizeMb = 0; break;
            case "v480": o.ResolutionMode = 7; o.QualityPercent = 62; o.TargetVideoSizeMb = 0; break;
            case "hevc": o.VideoCodec = 1; o.ResolutionMode = 0; o.QualityPercent = 72; o.TargetVideoSizeMb = 0; break;
            case "mb10": o.TargetVideoSizeMb = 10; o.ResolutionMode = Math.Max(o.ResolutionMode, 2); break;
            case "mb25": o.TargetVideoSizeMb = 25; break;
            case "mb50": o.TargetVideoSizeMb = 50; break;
            // image
            case "webp": o.ImageFormatMode = 1; o.QualityPercent = 80; break;
            case "jpg": o.ImageFormatMode = 2; o.QualityPercent = 80; break;
            case "keep": o.ImageFormatMode = 3; break;
            case "px1920": o.ResolutionMode = 1; break;
            case "px1280": o.ResolutionMode = 2; break;
            case "px1024": o.ResolutionMode = 3; break;
            case "px512": o.ResolutionMode = 8; break;
            case "half": o.ResolutionMode = 6; break;
            // audio
            case "a128": o.AudioFormatMode = 0; o.AudioKbps = 128; break;
            case "a64": o.AudioFormatMode = 0; o.AudioKbps = 64; break;
            case "aac96": o.AudioFormatMode = 1; o.AudioKbps = 96; break;
            case "opus48": o.AudioFormatMode = 2; o.AudioKbps = 48; break;
            // any kind: quality levels (documents use DocumentLevel)
            case "high" or "print": o.QualityPercent = 88; o.DocumentLevel = 0; o.ResolutionMode = Math.Min(o.ResolutionMode, 1); break;
            case "balanced": o.QualityPercent = 75; o.DocumentLevel = 1; break;
            case "max": o.QualityPercent = 45; o.DocumentLevel = 2; o.ResolutionMode = 2; o.ImageFormatMode = o.ImageFormatMode == 3 ? 3 : 1; break;
        }
        return o;
    }

    // ------------------------------------------------------------------ dimensions & estimates

    /// <summary>محاسبه دقیق ابعاد خروجی با حفظ نسبت تصویر (پشتیبانی کامل از حالت عمودی و افقی بدون بزرگ‌نمایی اضافی).</summary>
    public static (int OutW, int OutH) ComputeTargetDimensions(int origW, int origH, FileKind kind, CompressionSettings opts)
    {
        if (origW <= 0 || origH <= 0) return (0, 0);

        double outW = origW;
        double outH = origH;

        switch (opts.ResolutionMode)
        {
            case 5: outW *= 0.75; outH *= 0.75; break;
            case 6: outW *= 0.50; outH *= 0.50; break;
            default:
                int max = MaxSideFor(opts.ResolutionMode);
                if (max > 0) ScaleToMaxLongSide(ref outW, ref outH, max);
                break;
        }

        int finalW = Math.Max(2, (int)Math.Round(outW));
        int finalH = Math.Max(2, (int)Math.Round(outH));

        if (kind == FileKind.Video)
        {
            // libx264 نیازمند ابعاد زوج است
            finalW = Math.Max(2, (finalW / 2) * 2);
            finalH = Math.Max(2, (finalH / 2) * 2);
        }

        return (finalW, finalH);
    }

    private static int MaxSideFor(int resolutionMode) => resolutionMode switch
    {
        1 => 1920,
        2 => 1280,
        3 => 1024,
        4 => 720,
        7 => 854,
        8 => 512,
        _ => 0
    };

    private static void ScaleToMaxLongSide(ref double w, ref double h, double maxSide)
    {
        double longSide = Math.Max(w, h);
        if (longSide <= maxSide) return;
        double factor = maxSide / longSide;
        w *= factor;
        h *= factor;
    }

    /// <summary>تخمین هوشمند حجم و ابعاد خروجی قبل از شروع کم‌حجم‌سازی (برای عکس، ویدیو و صدا).</summary>
    public static CompressionEstimate EstimateCompressedOutput(string path, MediaMeta meta, CompressionSettings opts)
    {
        var kind = FileKinds.Of(path);
        var (ext, _) = GetOutputSpec(path, "compress", opts);
        long origBytes = meta.SizeBytes;
        if (origBytes <= 0)
        {
            try { origBytes = File.Exists(path) ? new FileInfo(path).Length : 0; } catch { }
        }

        var (outW, outH) = ComputeTargetDimensions(meta.Width, meta.Height, kind, opts);
        double pixelRatio = (meta.Width > 0 && meta.Height > 0 && outW > 0 && outH > 0)
            ? ((double)outW * outH) / ((double)meta.Width * meta.Height)
            : 1.0;

        long estBytes = origBytes;

        if (kind == FileKind.Image)
        {
            double q = Math.Clamp(opts.QualityPercent, 15, 95) / 100.0;
            if (outW > 0 && outH > 0)
            {
                double pixels = (double)outW * outH;
                double bpp = ext switch
                {
                    ".webp" => 0.14 + 1.35 * Math.Pow(q, 2.2),
                    ".png" => 2.2 + 2.8 * q,
                    _ => 0.22 + 1.95 * Math.Pow(q, 2.1) // jpg
                };
                long rawEst = (long)(pixels * bpp / 8.0);
                double origScaled = origBytes * Math.Pow(pixelRatio, 0.78) * (ext == ".webp" ? 0.72 : 0.92);
                estBytes = ext == ".png"
                    ? Math.Min(origBytes, Math.Max(4096, (long)(origBytes * Math.Pow(pixelRatio, 0.85) * 0.88)))
                    : Math.Max(4096, (long)Math.Min(origBytes * 0.96, (rawEst * 0.65 + origScaled * 0.35)));
            }
            else
            {
                estBytes = Math.Max(4096, (long)(origBytes * (0.20 + 0.65 * q)));
            }
        }
        else if (kind == FileKind.Video)
        {
            int crf = opts.EffectiveVideoCrf;
            int audioKbps = opts.EffectiveAudioKbps;
            double codecFactor = opts.VideoCodec == 1 ? 0.6 : 1.0;

            if (opts.TargetVideoSizeMb > 0)
            {
                long targetCap = (long)(opts.TargetVideoSizeMb * 1024.0 * 1024.0 * 0.96);
                estBytes = origBytes > 0 ? Math.Min(origBytes, targetCap) : targetCap;
            }
            else if (meta.DurationSeconds > 0.5 && outW > 0 && outH > 0)
            {
                // برآورد بیت‌ریت libx264 بر اساس رزولوشن و CRF
                double refPixels = 1280.0 * 720.0;
                double resFactor = Math.Pow(((double)outW * outH) / refPixels, 0.78);
                double crfFactor = Math.Pow(2.0, (27.0 - crf) / 6.0);
                double videoKbps = Math.Clamp(1200.0 * resFactor * crfFactor * codecFactor, 120.0, 14000.0);
                long byBitrate = (long)(((videoKbps + audioKbps) * 1000.0 / 8.0) * meta.DurationSeconds);

                // اگر ویدیوی اصلی خودش کم‌تحرک یا کم‌بیت‌ریت است، با حجم اصلی متعادل کن
                double ratioFallback = Math.Clamp(Math.Pow(pixelRatio, 0.72) * Math.Pow(2.0, (24.0 - crf) / 8.0) * codecFactor, 0.08, 0.92);
                long byRatio = (long)(origBytes * ratioFallback);
                estBytes = origBytes > 0
                    ? Math.Max(32_768, Math.Min((long)(origBytes * 0.95), (long)(byBitrate * 0.6 + byRatio * 0.4)))
                    : Math.Max(32_768, byBitrate);
            }
            else
            {
                double ratio = Math.Clamp(Math.Pow(pixelRatio, 0.75) * (0.18 + 0.65 * (opts.QualityPercent / 100.0)) * codecFactor, 0.1, 0.90);
                estBytes = Math.Max(32_768, (long)(origBytes * ratio));
            }
        }
        else if (kind == FileKind.Audio)
        {
            if (meta.DurationSeconds > 0.5)
                estBytes = Math.Max(8192, (long)((opts.EffectiveAudioKbps * 1000.0 / 8.0) * meta.DurationSeconds));
            else
                estBytes = Math.Max(8192, (long)(origBytes * 0.55));
        }
        else if (DocumentTools.IsPdf(path) || DocumentTools.IsOffice(path))
        {
            double ratio = opts.DocumentLevel switch { 0 => 0.85, 1 => 0.6, _ => 0.4 };
            estBytes = (long)(origBytes * ratio);
        }

        return new CompressionEstimate(meta.Width, meta.Height, outW, outH, origBytes, estBytes, ext);
    }

    // ------------------------------------------------------------------ output naming

    public static (string Extension, string Suffix) GetOutputSpec(string input, string action, CompressionSettings? opts = null)
    {
        var (verb, _) = ParseAction(action);
        string inExt = Path.GetExtension(input).ToLowerInvariant();
        var kind = FileKinds.FromExtension(inExt);
        opts ??= SettingsService.Current.Compression;

        switch (verb)
        {
            case "compress":
                if (kind == FileKind.Video) return (".mp4", "_small");
                if (kind == FileKind.Audio) return (opts.AudioFormatMode switch { 1 => ".m4a", 2 => ".opus", _ => ".mp3" }, "_small");
                if (kind == FileKind.Image)
                {
                    string imgExt = opts.ImageFormatMode switch
                    {
                        1 => ".webp",
                        2 => ".jpg",
                        3 => inExt is ".png" or ".jpg" or ".jpeg" or ".webp" ? (inExt == ".jpeg" ? ".jpg" : inExt) : ".jpg",
                        _ => inExt is ".png" or ".webp" or ".gif" ? ".webp" : ".jpg"
                    };
                    return (imgExt, "_small");
                }
                if (DocumentTools.IsPdf(input) || DocumentTools.IsOffice(input)) return (inExt, "_small");
                return (".zip", string.Empty); // other files: maximum ZIP next to the original

            case "zipeach": return (".zip", string.Empty);
            case "mute": return (VideoContainersKept.Contains(inExt) ? inExt : ".mp4", "_muted");
            case "rotate":
                return kind == FileKind.Video
                    ? (VideoContainersKept.Contains(inExt) ? inExt : ".mp4", "_rotated")
                    : (KeptImageExt(inExt), "_rotated");
            case "gray": return (KeptImageExt(inExt), "_bw");
            case "strip": return (KeptImageExt(inExt), "_clean");
            case "resize": return (KeptImageExt(inExt), "_resized");
            case "normalize": return (AudioExtensionsKept.Contains(inExt) ? inExt : ".mp3", "_normalized");
            case "silence": return (AudioExtensionsKept.Contains(inExt) ? inExt : ".mp3", "_trimmed");
            case "pdfimages": return (string.Empty, "_pages");
            case "jpg" or "png" when kind == FileKind.Video: return ("." + verb, "_frame");
        }

        return ("." + verb, "_converted");
    }

    private static string KeptImageExt(string inExt) => ImageExtensionsKept.Contains(inExt) ? (inExt == ".jpeg" ? ".jpg" : inExt) : ".jpg";

    public static string GetOutputPath(string input, string action, CompressionSettings? opts = null)
    {
        var (ext, suffix) = GetOutputSpec(input, action, opts);
        string dir = Path.GetDirectoryName(input)!;
        string name = Path.GetFileNameWithoutExtension(input.TrimEnd('\\', '/'));
        return GetUniquePath(Path.Combine(dir, name + suffix + ext));
    }

    public static string GetUniquePath(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path)) return path;
        string dir = Path.GetDirectoryName(path)!;
        string name = Path.GetFileNameWithoutExtension(path);
        string ext = Path.GetExtension(path);
        for (int i = 2; ; i++)
        {
            string candidate = Path.Combine(dir, $"{name} ({i}){ext}");
            if (!File.Exists(candidate) && !Directory.Exists(candidate)) return candidate;
        }
    }

    // ------------------------------------------------------------------ FFmpeg arguments

    public static List<string> BuildArguments(string action, string input, string output, CompressionSettings? opts = null, MediaMeta? meta = null, MediaStreams? streams = null)
    {
        opts ??= SettingsService.Current.Compression;
        var (verb, _) = ParseAction(action);
        string inExt = Path.GetExtension(input).ToLowerInvariant();
        string outExt = Path.GetExtension(output).ToLowerInvariant();
        var kind = FileKinds.FromExtension(inExt);
        bool videoInput = kind == FileKind.Video;
        bool animatedInput = videoInput || IsAnimatedCandidate(inExt);

        var args = new List<string> { "-hide_banner", "-nostdin", "-y", "-i", input };

        switch (verb)
        {
            case "mp4":
            case "mov":
                args.AddRange(new[] { "-map", "0:v:0", "-map", "0:a?", "-c:v", "libx264", "-preset", "fast", "-crf", "22", "-pix_fmt", "yuv420p",
                    "-vf", "scale=trunc(iw/2)*2:trunc(ih/2)*2", "-c:a", "aac", "-b:a", "160k", "-movflags", "+faststart" });
                break;

            case "mkv":
                args.AddRange(new[] { "-map", "0:v:0", "-map", "0:a?", "-map", "0:s?", "-c:v", "libx264", "-preset", "fast", "-crf", "20",
                    "-pix_fmt", "yuv420p", "-c:a", "aac", "-b:a", "192k", "-c:s", "copy" });
                break;

            case "webm":
                args.AddRange(new[] { "-map", "0:v:0", "-map", "0:a?", "-c:v", "libvpx-vp9", "-crf", "33", "-b:v", "0", "-row-mt", "1",
                    "-deadline", "good", "-cpu-used", "4", "-pix_fmt", "yuv420p", "-c:a", "libopus", "-b:a", "128k" });
                break;

            case "mp3": args.AddRange(new[] { "-vn", "-map", "0:a:0", "-c:a", "libmp3lame", "-q:a", "2" }); break;
            case "wav": args.AddRange(new[] { "-vn", "-map", "0:a:0", "-c:a", "pcm_s16le" }); break;
            case "m4a": args.AddRange(new[] { "-vn", "-map", "0:a:0", "-c:a", "aac", "-b:a", "192k", "-movflags", "+faststart" }); break;
            case "flac": args.AddRange(new[] { "-vn", "-map", "0:a:0", "-c:a", "flac", "-compression_level", "8" }); break;
            case "opus": args.AddRange(new[] { "-vn", "-map", "0:a:0", "-c:a", "libopus", "-b:a", "128k" }); break;

            case "gif":
                args.AddRange(new[]
                {
                    "-vf", "fps=12,scale='min(480,iw)':-1:flags=lanczos,split[s0][s1];[s0]palettegen=stats_mode=diff[p];[s1][p]paletteuse=dither=bayer:bayer_scale=5",
                    "-loop", "0"
                });
                break;

            case "webp":
                if (animatedInput)
                    args.AddRange(new[] { "-vf", "fps=12,scale='min(480,iw)':-1", "-c:v", "libwebp", "-loop", "0", "-quality", "75", "-an" });
                else
                    args.AddRange(new[] { "-c:v", "libwebp", "-quality", "85", "-frames:v", "1", "-update", "1" });
                break;

            case "png":
                if (videoInput) args.AddRange(new[] { "-vf", "thumbnail", "-frames:v", "1", "-update", "1" });
                else args.AddRange(new[] { "-frames:v", "1", "-update", "1" });
                break;

            case "jpg":
            case "bmp":
                if (videoInput) args.AddRange(new[] { "-vf", "thumbnail" });
                else if (verb == "jpg" && AlphaImageExtensions.Contains(inExt)) args.AddRange(new[] { "-vf", FlattenFilter });
                if (verb == "jpg") args.AddRange(new[] { "-q:v", "2" });
                args.AddRange(new[] { "-frames:v", "1", "-update", "1" });
                break;

            case "ico":
                args.AddRange(new[] { "-vf", "scale=w='min(256,iw)':h='min(256,ih)':force_original_aspect_ratio=decrease", "-frames:v", "1", "-update", "1" });
                break;

            case "avif":
                args.AddRange(new[] { "-c:v", "libaom-av1", "-still-picture", "1", "-crf", "30", "-b:v", "0", "-cpu-used", "6",
                    "-row-mt", "1", "-pix_fmt", "yuv420p", "-frames:v", "1", "-update", "1" });
                break;

            case "mute":
                args.AddRange(new[] { "-map", "0", "-map", "-0:a", "-c", "copy" });
                break;

            case "rotate":
                if (videoInput)
                {
                    args.AddRange(new[] { "-vf", "transpose=1" });
                    args.AddRange(VideoEncodeArgs(outExt, crf: 18));
                    args.AddRange(new[] { "-c:a", "copy" });
                }
                else
                {
                    args.AddRange(new[] { "-vf", "transpose=1" });
                    args.AddRange(ImageEncodeArgs(outExt));
                }
                break;

            case "gray":
                args.AddRange(new[] { "-vf", "hue=s=0" });
                args.AddRange(ImageEncodeArgs(outExt));
                break;

            case "strip":
                args.AddRange(new[] { "-map_metadata", "-1" });
                args.AddRange(ImageEncodeArgs(outExt));
                break;

            case "resize":
            {
                string scale = BuildScaleFilter(opts.ResolutionMode, isVideo: false);
                if (!string.IsNullOrEmpty(scale)) args.AddRange(new[] { "-vf", scale });
                args.AddRange(ImageEncodeArgs(outExt, jpgQ: 3));
                break;
            }

            case "normalize":
                args.AddRange(new[] { "-vn", "-af", "loudnorm=I=-16:TP=-1.5:LRA=11" });
                args.AddRange(AudioEncodeArgs(outExt, 0));
                break;

            case "silence":
                args.AddRange(new[] { "-vn", "-af",
                    "silenceremove=start_periods=1:start_threshold=-50dB:start_silence=0.2,areverse,silenceremove=start_periods=1:start_threshold=-50dB:start_silence=0.2,areverse" });
                args.AddRange(AudioEncodeArgs(outExt, 0));
                break;

            case "compress":
                BuildCompressArguments(args, kind, input, output, opts, meta ?? MediaProbeService.GetMediaMeta(input), streams);
                break;

            default:
                throw new ArgumentException($"Unknown action: {action}", nameof(action));
        }

        args.AddRange(new[] { "-progress", "pipe:1", "-nostats", output });
        return args;
    }

    /// <summary>Paints transparent pixels white before JPG (otherwise they turn black).</summary>
    public const string FlattenFilter = "format=rgba,split[fg][bg];[bg]drawbox=c=white@1:replace=1:t=fill[w];[w][fg]overlay=format=auto,format=yuvj444p";

    /// <summary>Stream-copy arguments tried before re-encoding (instant and lossless when the codecs fit the container).</summary>
    public static List<string>? BuildRemuxArguments(string action, string input, string output, MediaStreams streams)
    {
        var (verb, _) = ParseAction(action);
        bool copyOk = verb switch
        {
            "mkv" => streams.HasVideo,
            "mp4" or "mov" => streams.VideoCodec is "h264" or "hevc" or "av1" or "mpeg4"
                              && (streams.AudioCodec is null or "aac" or "mp3" or "ac3" or "eac3" or "alac" or "opus"),
            "webm" => streams.VideoCodec is "vp8" or "vp9" or "av1" && (streams.AudioCodec is null or "opus" or "vorbis"),
            "m4a" => streams.AudioCodec is "aac" or "alac",
            "mp3" => streams.AudioCodec == "mp3",
            "opus" => streams.AudioCodec == "opus",
            "flac" => streams.AudioCodec == "flac",
            _ => false
        };
        if (!copyOk) return null;

        var args = new List<string> { "-hide_banner", "-nostdin", "-y", "-i", input };
        if (verb is "m4a" or "mp3" or "opus" or "flac")
            args.AddRange(new[] { "-vn", "-map", "0:a:0", "-c:a", "copy" });
        else if (verb == "mkv")
            args.AddRange(new[] { "-map", "0", "-c", "copy" });
        else
            args.AddRange(new[] { "-map", "0:v:0", "-map", "0:a?", "-c", "copy" });
        if (verb is "mp4" or "mov" or "m4a")
        {
            args.AddRange(new[] { "-movflags", "+faststart" });
            if (streams.VideoCodec == "hevc") args.AddRange(new[] { "-tag:v", "hvc1" });
        }
        args.AddRange(new[] { "-progress", "pipe:1", "-nostats", output });
        return args;
    }

    private static IEnumerable<string> VideoEncodeArgs(string outExt, int crf)
    {
        if (outExt == ".webm")
            return new[] { "-c:v", "libvpx-vp9", "-crf", (crf + 13).ToString(CultureInfo.InvariantCulture), "-b:v", "0", "-row-mt", "1", "-deadline", "good", "-cpu-used", "4" };
        return new[] { "-c:v", "libx264", "-preset", "medium", "-crf", crf.ToString(CultureInfo.InvariantCulture), "-pix_fmt", "yuv420p" };
    }

    private static IEnumerable<string> ImageEncodeArgs(string outExt, int jpgQ = 2) => outExt switch
    {
        ".jpg" or ".jpeg" => new[] { "-q:v", jpgQ.ToString(CultureInfo.InvariantCulture), "-frames:v", "1", "-update", "1" },
        ".webp" => new[] { "-c:v", "libwebp", "-quality", "90", "-frames:v", "1", "-update", "1" },
        ".png" => new[] { "-compression_level", "9", "-frames:v", "1", "-update", "1" },
        _ => new[] { "-frames:v", "1", "-update", "1" }
    };

    /// <summary>Encoder for an audio output chosen by extension; kbps 0 = high-quality default.</summary>
    public static IEnumerable<string> AudioEncodeArgs(string outExt, int kbps)
    {
        string b = (kbps > 0 ? kbps : 192).ToString(CultureInfo.InvariantCulture) + "k";
        return outExt switch
        {
            ".mp3" => kbps > 0 ? new[] { "-c:a", "libmp3lame", "-b:a", b } : new[] { "-c:a", "libmp3lame", "-q:a", "2" },
            ".m4a" or ".aac" => new[] { "-c:a", "aac", "-b:a", b },
            ".wav" => new[] { "-c:a", "pcm_s16le" },
            ".aiff" => new[] { "-c:a", "pcm_s16be" },
            ".flac" => new[] { "-c:a", "flac" },
            ".ogg" => new[] { "-c:a", "libvorbis", "-q:a", "5" },
            ".opus" => new[] { "-c:a", "libopus", "-b:a", kbps > 0 ? b : "128k" },
            ".wma" => new[] { "-c:a", "wmav2", "-b:a", b },
            _ => new[] { "-c:a", "libmp3lame", "-q:a", "2" }
        };
    }

    private static void BuildCompressArguments(
        List<string> args, FileKind kind, string input, string output, CompressionSettings opts, MediaMeta meta, MediaStreams? streams)
    {
        if (kind == FileKind.Video)
        {
            string scaleExpr = BuildScaleFilter(opts.ResolutionMode, isVideo: true);
            int audioKbps = opts.EffectiveAudioKbps;
            bool hevc = opts.VideoCodec == 1;
            double duration = meta.DurationSeconds > 0 ? meta.DurationSeconds : streams?.DurationSeconds ?? 0;

            args.AddRange(new[] { "-map", "0:v:0", "-map", "0:a?" });
            args.AddRange(hevc
                ? new[] { "-c:v", "libx265", "-preset", "medium", "-tag:v", "hvc1", "-pix_fmt", "yuv420p", "-x265-params", "log-level=error" }
                : new[] { "-c:v", "libx264", "-preset", "medium", "-pix_fmt", "yuv420p" });

            if (opts.TargetVideoSizeMb > 0 && duration > 1.0)
            {
                long targetBits = (long)(opts.TargetVideoSizeMb * 1024.0 * 1024.0 * 8.0 * 0.93);
                long totalKbps = (long)(targetBits / duration / 1000.0);
                int adjAudio = totalKbps < 320 ? 64 : audioKbps;
                long videoKbps = Math.Clamp(totalKbps - adjAudio, 80, 12000);
                audioKbps = adjAudio;
                args.AddRange(new[]
                {
                    "-b:v", $"{videoKbps}k",
                    "-maxrate", $"{(long)(videoKbps * 1.35)}k",
                    "-bufsize", $"{videoKbps * 2}k"
                });
            }
            else
            {
                int crf = hevc ? Math.Clamp(opts.EffectiveVideoCrf + 4, 20, 40) : opts.EffectiveVideoCrf;
                args.AddRange(new[] { "-crf", crf.ToString(CultureInfo.InvariantCulture) });
            }

            args.AddRange(new[]
            {
                "-vf", scaleExpr,
                "-c:a", "aac", "-b:a", $"{audioKbps}k",
                "-movflags", "+faststart"
            });
            return;
        }

        if (kind == FileKind.Audio)
        {
            args.AddRange(new[] { "-vn", "-map", "0:a:0" });
            args.AddRange(AudioEncodeArgs(Path.GetExtension(output).ToLowerInvariant(), opts.EffectiveAudioKbps));
            return;
        }

        // Image compression
        string inExt = Path.GetExtension(input).ToLowerInvariant();
        string outExt = Path.GetExtension(output).ToLowerInvariant();
        string? imgScale = BuildScaleFilter(opts.ResolutionMode, isVideo: false);
        if (outExt == ".jpg" && AlphaImageExtensions.Contains(inExt))
            imgScale = string.IsNullOrEmpty(imgScale) ? FlattenFilter : imgScale + "," + FlattenFilter;
        if (!string.IsNullOrEmpty(imgScale))
            args.AddRange(new[] { "-vf", imgScale });

        if (outExt == ".webp")
        {
            args.AddRange(new[] { "-c:v", "libwebp", "-quality", opts.QualityPercent.ToString(CultureInfo.InvariantCulture), "-frames:v", "1", "-update", "1" });
        }
        else if (outExt == ".png")
        {
            args.AddRange(new[] { "-compression_level", "9", "-frames:v", "1", "-update", "1" });
        }
        else
        {
            args.AddRange(new[] { "-q:v", opts.EffectiveJpgQ.ToString(CultureInfo.InvariantCulture), "-frames:v", "1", "-update", "1" });
        }
    }

    private static string BuildScaleFilter(int resolutionMode, bool isVideo)
    {
        if (resolutionMode == 0)
            return isVideo ? "scale=trunc(iw/2)*2:trunc(ih/2)*2" : string.Empty;

        if (resolutionMode == 5) // 75%
            return isVideo ? "scale=trunc(iw*0.75/2)*2:trunc(ih*0.75/2)*2" : "scale=trunc(iw*0.75):trunc(ih*0.75)";

        if (resolutionMode == 6) // 50%
            return isVideo ? "scale=trunc(iw*0.5/2)*2:trunc(ih*0.5/2)*2" : "scale=trunc(iw*0.5):trunc(ih*0.5)";

        int maxSide = MaxSideFor(resolutionMode);
        if (maxSide == 0) maxSide = 1280;

        // مقیاس‌دهی هوشمند روی ضلع بزرگ‌تر (هم برای عمودی و هم برای افقی، بدون بزرگ‌نمایی فایل‌های کوچک)
        return isVideo
            ? $"scale='if(gte(iw,ih),trunc(min({maxSide},iw)/2)*2,-2)':'if(gte(iw,ih),-2,trunc(min({maxSide},ih)/2)*2)'"
            : $"scale='if(gte(iw,ih),min({maxSide},iw),-1)':'if(gte(iw,ih),-1,min({maxSide},ih))'";
    }

    // ------------------------------------------------------------------ running

    public async Task<ConversionResult> ConvertFilesAsync(
        IEnumerable<string> items,
        string action,
        IProgress<ConversionProgress>? progress = null,
        CancellationToken ct = default,
        CompressionSettings? compressionOverride = null)
    {
        var (verb, preset) = ParseAction(action);
        var compOpts = ApplyPreset(compressionOverride ?? SettingsService.Current.Compression, preset);
        var inputList = items.Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
        if (inputList.Count == 0)
            return new ConversionResult(false, "فایلی انتخاب نشده است.", Array.Empty<string>());

        try
        {
            if (verb == "zip")
                return await CreateZipAsync(inputList, ct);
            if (verb == "zipeach")
                return await ZipEachAsync(inputList, progress, ct);

            var files = ExpandInputs(inputList, action);
            if (files.Count == 0)
                return new ConversionResult(false, $"هیچ‌کدام از فایل‌ها برای «{ActionLabel(action)}» مناسب نیستند.", Array.Empty<string>());

            if (verb == "pdfmerge")
                return await RunSingleOutputAsync(files, progress, ct, "Merged", ".pdf", (o, c) => DocumentTools.MergePdfs(files, o, c), "PDFها ادغام شدند");
            if (verb == "pdf")
                return await RunSingleOutputAsync(files, progress, ct, files.Count == 1 ? Path.GetFileNameWithoutExtension(files[0]) : "Images", ".pdf",
                    (o, c) => DocumentTools.ImagesToPdf(files, o, c), $"PDF از {files.Count} تصویر ساخته شد");

            bool needsFfmpeg = files.Any(f => NeedsFfmpeg(verb, f));
            string? ffmpegPath = FfmpegManager.GetFfmpegPath();
            if (needsFfmpeg && ffmpegPath == null)
                return new ConversionResult(false, "FFmpeg یافت نشد! از داشبورد ← تنظیمات، دکمه «نصب خودکار FFmpeg» را بزنید.", Array.Empty<string>());

            var outputs = new List<string>();
            var outputMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var errors = new List<string>();
            int alreadySmall = 0;
            long origTotal = 0;
            long outTotal = 0;

            for (int i = 0; i < files.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                string file = files[i];
                int index = i;
                void Report(double f) => progress?.Report(new ConversionProgress(index, files.Count, Path.GetFileName(file), f));
                Report(0);

                string output = verb == "pdfimages"
                    ? GetUniquePath(Path.Combine(Path.GetDirectoryName(file)!, Path.GetFileNameWithoutExtension(file) + "_pages"))
                    : GetOutputPath(file, action, compOpts);

                bool ok;
                string error;
                try
                {
                    (ok, error) = await ProcessOneAsync(verb, action, file, output, compOpts, ffmpegPath, Report, ct);
                }
                catch (OperationCanceledException)
                {
                    TryDelete(output);
                    throw;
                }

                bool produced = ok && (verb == "pdfimages" ? Directory.Exists(output) : File.Exists(output) && new FileInfo(output).Length > 0);
                if (produced && verb == "compress" && File.Exists(output) && new FileInfo(output).Length >= new FileInfo(file).Length)
                {
                    // Already optimal: never hand back a "compressed" file that is bigger than the original.
                    TryDelete(output);
                    alreadySmall++;
                    Report(1);
                    continue;
                }

                if (produced)
                {
                    outputs.Add(output);
                    outputMap[file] = output;
                    try
                    {
                        if (File.Exists(output))
                        {
                            origTotal += new FileInfo(file).Length;
                            outTotal += new FileInfo(output).Length;
                        }
                    }
                    catch { }

                    // Frames and page images are extras taken from a file, never a replacement for it.
                    bool derivative = verb == "pdfimages" || (FileKinds.IsVideo(file) && verb is "jpg" or "png");
                    if (MoveOriginalsToRecycleBin && !derivative)
                    {
                        try
                        {
                            FileSystem.DeleteFile(file, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
                        }
                        catch (Exception ex)
                        {
                            AppLog.Warn($"Could not recycle {file}: {ex.Message}");
                        }
                    }
                }
                else
                {
                    if (verb == "pdfimages") { try { if (Directory.Exists(output)) Directory.Delete(output, true); } catch { } }
                    else TryDelete(output);
                    errors.Add($"{Path.GetFileName(file)}: {error}");
                    AppLog.Warn($"Action {action} failed for {file}: {error}");
                }

                Report(1);
            }

            if (outputs.Count == 0)
            {
                if (alreadySmall > 0 && errors.Count == 0)
                    return new ConversionResult(true, alreadySmall == 1
                        ? "این فایل از قبل بهینه است؛ کوچک‌تر نشد و دست‌نخورده ماند."
                        : $"{alreadySmall} فایل از قبل بهینه بودند و دست‌نخورده ماندند.", outputs, outputMap);
                return new ConversionResult(false, "عملیات ناموفق بود. " + (errors.FirstOrDefault() ?? string.Empty), outputs, outputMap);
            }

            string msg = $"{outputs.Count} از {files.Count} فایل با موفقیت پردازش شد ({ActionLabel(action)}).";
            if (origTotal > 0 && outTotal > 0)
            {
                long saved = origTotal - outTotal;
                if (saved > 0)
                {
                    int pct = (int)Math.Round(saved * 100.0 / origTotal);
                    msg += $" حجم: {FileKinds.FormatSize(origTotal)} ← {FileKinds.FormatSize(outTotal)} ({pct}٪ کاهش)";
                }
                else
                {
                    msg += $" حجم خروجی: {FileKinds.FormatSize(outTotal)}";
                }
            }
            if (alreadySmall > 0) msg += $" | {alreadySmall} فایل از قبل بهینه بود";
            if (errors.Count > 0)
                msg += $" | {errors.Count} خطا";

            return new ConversionResult(true, msg, outputs, outputMap);
        }
        catch (OperationCanceledException)
        {
            return new ConversionResult(false, "عملیات لغو شد.", Array.Empty<string>());
        }
        catch (Exception ex)
        {
            AppLog.Error($"Conversion {action} failed", ex);
            return new ConversionResult(false, $"خطا: {ex.Message}", Array.Empty<string>());
        }
    }

    public static bool NeedsFfmpeg(string verb, string file)
    {
        if (verb is "zip" or "zipeach" or "pdf" or "pdfmerge" or "pdfimages") return false;
        if (verb == "compress")
        {
            var kind = FileKinds.FromExtension(Path.GetExtension(file));
            return kind is FileKind.Video or FileKind.Audio or FileKind.Image;
        }
        return true;
    }

    /// <summary>True when any of the items would need FFmpeg for this action (used to prompt before starting).</summary>
    public static bool ActionNeedsFfmpeg(IEnumerable<string> items, string action)
    {
        var (verb, _) = ParseAction(action);
        if (verb is "zip" or "zipeach" or "pdf" or "pdfmerge" or "pdfimages" or "shelf" or "copypath") return false;
        if (verb == "trim") return true;
        return ExpandInputs(items, action).Any(f => NeedsFfmpeg(verb, f));
    }

    private async Task<(bool Ok, string Error)> ProcessOneAsync(string verb, string action, string file, string output,
        CompressionSettings opts, string? ffmpegPath, Action<double> report, CancellationToken ct)
    {
        if (verb == "pdfimages")
        {
            var r = await DocumentTools.PdfToImagesAsync(file, output, new Progress<double>(report), ct);
            return (r.Success, r.Error);
        }

        if (verb == "compress" && !NeedsFfmpeg(verb, file))
        {
            if (DocumentTools.IsPdf(file))
            {
                var r = await Task.Run(() => DocumentTools.CompressPdf(file, output, opts.DocumentLevel, ct), ct);
                return (r.Success, r.Error);
            }
            if (DocumentTools.IsOffice(file))
            {
                var r = await Task.Run(() => DocumentTools.CompressOffice(file, output, opts.DocumentLevel, ct), ct);
                return (r.Success, r.Error);
            }
            return await Task.Run(() => ZipSingle(file, output, ct), ct);
        }

        var meta = MediaProbeService.GetMediaMeta(file);
        MediaStreams? streams = null;
        if (verb is "mp4" or "mov" or "mkv" or "webm" or "m4a" or "mp3" or "opus" or "flac" || (verb == "compress" && FileKinds.IsVideo(file) && meta.DurationSeconds <= 0))
            streams = await FfmpegProbe.ProbeAsync(ffmpegPath!, file, ct);

        if (streams != null)
        {
            var remux = BuildRemuxArguments(action, file, output, streams);
            if (remux != null)
            {
                var (copied, _) = await RunFfmpegAsync(ffmpegPath!, remux, report, ct, streams.DurationSeconds);
                if (copied && File.Exists(output) && new FileInfo(output).Length > 0) return (true, string.Empty);
                TryDelete(output);
            }
        }

        return await RunFfmpegAsync(ffmpegPath!, BuildArguments(action, file, output, opts, meta, streams), report, ct, streams?.DurationSeconds ?? 0);
    }

    private static (bool Ok, string Error) ZipSingle(string file, string output, CancellationToken ct)
    {
        try
        {
            using var archive = ZipFile.Open(output, ZipArchiveMode.Create);
            ct.ThrowIfCancellationRequested();
            archive.CreateEntryFromFile(file, Path.GetFileName(file), CompressionLevel.SmallestSize);
            return (true, string.Empty);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { return (false, ex.Message); }
    }

    private static async Task<ConversionResult> RunSingleOutputAsync(List<string> files, IProgress<ConversionProgress>? progress, CancellationToken ct,
        string baseName, string ext, Func<string, CancellationToken, DocumentResult> work, string doneMessage)
    {
        string dir = Path.GetDirectoryName(files[0])!;
        string name = files.Count > 1 ? $"{baseName}_{DateTime.Now:yyyyMMdd_HHmmss}" : baseName;
        string output = GetUniquePath(Path.Combine(dir, name + ext));
        progress?.Report(new ConversionProgress(0, 1, Path.GetFileName(output), 0.15));
        var r = await Task.Run(() => work(output, ct), ct);
        progress?.Report(new ConversionProgress(0, 1, Path.GetFileName(output), 1));
        if (!r.Success)
        {
            TryDelete(output);
            return new ConversionResult(false, "عملیات ناموفق بود: " + r.Error, Array.Empty<string>());
        }
        return new ConversionResult(true, $"{doneMessage}: {Path.GetFileName(output)} ({FileKinds.FormatSize(new FileInfo(output).Length)})", new[] { output });
    }

    // ------------------------------------------------------------------ trim

    public static List<string> BuildTrimArguments(string input, string output, TrimRequest req, MediaStreams streams)
    {
        double duration = streams.DurationSeconds;
        double start = Math.Max(0, req.Start);
        double end = duration > 0 ? Math.Min(req.End, duration) : req.End;
        string S(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
        string outExt = Path.GetExtension(output).ToLowerInvariant();
        bool isVideo = streams.HasVideo;
        var args = new List<string> { "-hide_banner", "-nostdin", "-y" };

        if (req.RemoveSelection)
        {
            // keep [0,start] + [end,duration]
            bool head = start > 0.05, tail = duration <= 0 || end < duration - 0.05;
            args.AddRange(new[] { "-i", input });
            var parts = new List<(string From, string? To)>();
            if (head) parts.Add(("0", S(start)));
            if (tail) parts.Add((S(end), null));
            var fc = new List<string>();
            string concatInputs = string.Empty;
            for (int i = 0; i < parts.Count; i++)
            {
                string range = parts[i].To == null ? $"start={parts[i].From}" : $"start={parts[i].From}:end={parts[i].To}";
                if (isVideo) fc.Add($"[0:v]trim={range},setpts=PTS-STARTPTS[v{i}]");
                if (streams.HasAudio) fc.Add($"[0:a]atrim={range},asetpts=PTS-STARTPTS[a{i}]");
                concatInputs += (isVideo ? $"[v{i}]" : string.Empty) + (streams.HasAudio ? $"[a{i}]" : string.Empty);
            }
            fc.Add($"{concatInputs}concat=n={parts.Count}:v={(isVideo ? 1 : 0)}:a={(streams.HasAudio ? 1 : 0)}" + (isVideo ? "[v]" : string.Empty) + (streams.HasAudio ? "[a]" : string.Empty));
            args.AddRange(new[] { "-filter_complex", string.Join(";", fc) });
            if (isVideo) args.AddRange(new[] { "-map", "[v]" });
            if (streams.HasAudio) args.AddRange(new[] { "-map", "[a]" });
            if (isVideo) args.AddRange(VideoEncodeArgs(outExt, 18));
            if (streams.HasAudio) args.AddRange(isVideo ? (outExt == ".webm" ? new[] { "-c:a", "libopus", "-b:a", "160k" } : new[] { "-c:a", "aac", "-b:a", "192k" }) : AudioEncodeArgs(outExt, 0));
            if (outExt is ".mp4" or ".mov" or ".m4v" or ".m4a") args.AddRange(new[] { "-movflags", "+faststart" });
        }
        else
        {
            double length = Math.Max(0.05, end - start);
            args.AddRange(new[] { "-ss", S(start), "-i", input, "-t", S(length) });
            if (!req.Precise && !req.FadeAudio)
            {
                args.AddRange(new[] { "-map", "0:v?", "-map", "0:a?", "-c", "copy", "-avoid_negative_ts", "make_zero" });
            }
            else
            {
                if (req.FadeAudio && streams.HasAudio)
                {
                    double fade = Math.Clamp(length / 4, 0.2, 2.0);
                    args.AddRange(new[] { "-af", $"afade=t=in:st=0:d={S(fade)},afade=t=out:st={S(length - fade)}:d={S(fade)}" });
                }
                if (isVideo)
                {
                    args.AddRange(new[] { "-map", "0:v:0", "-map", "0:a?" });
                    args.AddRange(VideoEncodeArgs(outExt, 18));
                    args.AddRange(outExt == ".webm" ? new[] { "-c:a", "libopus", "-b:a", "160k" } : new[] { "-c:a", "aac", "-b:a", "192k" });
                }
                else
                {
                    args.AddRange(new[] { "-vn", "-map", "0:a:0" });
                    args.AddRange(AudioEncodeArgs(outExt, 0));
                }
            }
            if (outExt is ".mp4" or ".mov" or ".m4v" or ".m4a") args.AddRange(new[] { "-movflags", "+faststart" });
        }

        args.AddRange(new[] { "-progress", "pipe:1", "-nostats", output });
        return args;
    }

    /// <summary>Output path for a trim: the original container for a fast cut, a widely supported one when re-encoding.</summary>
    public static string GetTrimOutputPath(string input, TrimRequest req, MediaStreams streams)
    {
        string ext = Path.GetExtension(input).ToLowerInvariant();
        bool reencode = req.Precise || req.RemoveSelection || req.FadeAudio;
        if (reencode)
        {
            if (streams.HasVideo && !VideoContainersKept.Contains(ext)) ext = ".mp4";
            else if (!streams.HasVideo && !AudioExtensionsKept.Contains(ext)) ext = ".mp3";
        }
        string suffix = req.RemoveSelection ? "_cut" : "_trim";
        return GetUniquePath(Path.Combine(Path.GetDirectoryName(input)!, Path.GetFileNameWithoutExtension(input) + suffix + ext));
    }

    public static async Task<ConversionResult> TrimAsync(string input, TrimRequest req, MediaStreams streams, IProgress<double>? progress, CancellationToken ct)
    {
        string? ffmpeg = FfmpegManager.GetFfmpegPath();
        if (ffmpeg == null) return new ConversionResult(false, "FFmpeg نصب نیست.", Array.Empty<string>());
        if (req.End - req.Start < 0.05) return new ConversionResult(false, "بازهٔ انتخاب‌شده خیلی کوتاه است.", Array.Empty<string>());

        string output = GetTrimOutputPath(input, req, streams);
        double expected = req.RemoveSelection
            ? Math.Max(0.1, streams.DurationSeconds - (req.End - req.Start))
            : req.End - req.Start;
        try
        {
            var (ok, error) = await RunFfmpegAsync(ffmpeg, BuildTrimArguments(input, output, req, streams), f => progress?.Report(f), ct, expected);
            if (ok && File.Exists(output) && new FileInfo(output).Length > 0)
                return new ConversionResult(true, $"برش انجام شد: {Path.GetFileName(output)} ({FileKinds.FormatSize(new FileInfo(output).Length)})", new[] { output });
            TryDelete(output);
            return new ConversionResult(false, "برش ناموفق بود: " + error, Array.Empty<string>());
        }
        catch (OperationCanceledException)
        {
            TryDelete(output);
            return new ConversionResult(false, "برش لغو شد.", Array.Empty<string>());
        }
    }

    public static string ActionLabel(string action)
    {
        var (verb, preset) = ParseAction(action);
        string label = ActionLabels.TryGetValue(verb, out var l) ? l : verb.ToUpperInvariant();
        if (preset != null && PresetLabels.TryGetValue(preset, out var p)) label += " — " + p;
        return label;
    }

    private static readonly Regex DurationRegex = new(@"Duration:\s*(\d+):(\d+):(\d+(?:\.\d+)?)", RegexOptions.Compiled);

    internal static async Task<(bool Ok, string Error)> RunFfmpegAsync(
        string ffmpegPath, List<string> arguments, Action<double>? onFraction, CancellationToken ct, double expectedDuration = 0)
    {
        var psi = new ProcessStartInfo
        {
            FileName = ffmpegPath,
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardError = true,
            RedirectStandardOutput = true
        };
        foreach (var a in arguments) psi.ArgumentList.Add(a);

        using var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        var stderrTail = new Queue<string>();
        double durationSeconds = expectedDuration;

        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data == null) return;
            lock (stderrTail)
            {
                if (durationSeconds <= 0)
                {
                    var m = DurationRegex.Match(e.Data);
                    if (m.Success)
                    {
                        durationSeconds = int.Parse(m.Groups[1].Value) * 3600
                                          + int.Parse(m.Groups[2].Value) * 60
                                          + double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
                    }
                }
                stderrTail.Enqueue(e.Data);
                while (stderrTail.Count > 12) stderrTail.Dequeue();
            }
        };

        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data == null || onFraction == null) return;
            if (e.Data.StartsWith("out_time_us=", StringComparison.Ordinal) || e.Data.StartsWith("out_time_ms=", StringComparison.Ordinal))
            {
                string value = e.Data[(e.Data.IndexOf('=') + 1)..];
                if (long.TryParse(value, out long micros) && durationSeconds > 0)
                    onFraction(Math.Clamp(micros / 1_000_000.0 / durationSeconds, 0, 1));
            }
        };

        try
        {
            if (!process.Start()) return (false, "اجرای FFmpeg ممکن نشد");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }

        process.BeginErrorReadLine();
        process.BeginOutputReadLine();

        try
        {
            await process.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(5000);
            }
            catch { }
            throw;
        }

        if (process.ExitCode == 0) return (true, string.Empty);

        string tail;
        lock (stderrTail) tail = stderrTail.LastOrDefault(l => !string.IsNullOrWhiteSpace(l)) ?? $"exit code {process.ExitCode}";
        return (false, tail);
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    // ------------------------------------------------------------------ zip

    private static async Task<ConversionResult> ZipEachAsync(List<string> items, IProgress<ConversionProgress>? progress, CancellationToken ct)
    {
        var outputs = new List<string>();
        var errors = new List<string>();
        for (int i = 0; i < items.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(new ConversionProgress(i, items.Count, Path.GetFileName(items[i]), 0));
            var r = await CreateZipAsync(new List<string> { items[i] }, ct);
            if (r.Success) outputs.AddRange(r.Outputs);
            else errors.Add(r.Message);
            progress?.Report(new ConversionProgress(i, items.Count, Path.GetFileName(items[i]), 1));
        }
        if (outputs.Count == 0) return new ConversionResult(false, errors.FirstOrDefault() ?? "فشرده‌سازی ناموفق بود.", outputs);
        string msg = $"{outputs.Count} آرشیو ZIP جداگانه ساخته شد.";
        if (errors.Count > 0) msg += $" | {errors.Count} خطا";
        return new ConversionResult(true, msg, outputs);
    }

    private static Task<ConversionResult> CreateZipAsync(List<string> items, CancellationToken ct)
    {
        return Task.Run(() =>
        {
            var existing = items.Where(p => File.Exists(p) || Directory.Exists(p)).ToList();
            if (existing.Count == 0)
                return new ConversionResult(false, "هیچ فایل معتبری برای فشرده‌سازی وجود ندارد.", Array.Empty<string>());

            string first = existing[0].TrimEnd('\\', '/');
            string targetDir = Path.GetDirectoryName(first) ?? Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
            string baseName = existing.Count == 1
                ? (Directory.Exists(first) ? Path.GetFileName(first) : Path.GetFileNameWithoutExtension(first))
                : $"Negarkhaneh_Archive_{DateTime.Now:yyyyMMdd_HHmmss}";
            string zipPath = GetUniquePath(Path.Combine(targetDir, baseName + ".zip"));

            int added = 0, skipped = 0;
            var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                using var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create);
                foreach (var item in existing)
                {
                    ct.ThrowIfCancellationRequested();
                    if (File.Exists(item))
                    {
                        if (TryAddEntry(archive, item, UniqueEntryName(usedNames, Path.GetFileName(item)))) added++;
                        else skipped++;
                    }
                    else
                    {
                        string root = item.TrimEnd('\\', '/');
                        string folderName = UniqueEntryName(usedNames, Path.GetFileName(root));
                        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
                        foreach (var file in Directory.EnumerateFiles(root, "*", options))
                        {
                            ct.ThrowIfCancellationRequested();
                            if (file.Equals(zipPath, StringComparison.OrdinalIgnoreCase)) continue;
                            string rel = Path.GetRelativePath(root, file).Replace('\\', '/');
                            if (TryAddEntry(archive, file, folderName + "/" + rel)) added++;
                            else skipped++;
                        }
                    }
                }
            }
            catch
            {
                TryDelete(zipPath);
                throw;
            }

            if (added == 0)
            {
                TryDelete(zipPath);
                return new ConversionResult(false, "هیچ فایلی قابل خواندن نبود.", Array.Empty<string>());
            }

            string msg = $"آرشیو ساخته شد: {Path.GetFileName(zipPath)} ({added} فایل، {FileKinds.FormatSize(new FileInfo(zipPath).Length)})";
            if (skipped > 0) msg += $" | {skipped} فایل قفل/غیرقابل‌خواندن رد شد";
            return new ConversionResult(true, msg, new[] { zipPath });
        }, ct);
    }

    private static string UniqueEntryName(HashSet<string> used, string name)
    {
        string candidate = name;
        for (int i = 2; !used.Add(candidate); i++)
            candidate = $"{Path.GetFileNameWithoutExtension(name)} ({i}){Path.GetExtension(name)}";
        return candidate;
    }

    private static bool TryAddEntry(ZipArchive archive, string file, string entryName)
    {
        try
        {
            var kind = FileKinds.FromExtension(Path.GetExtension(file));
            var level = kind is FileKind.Video or FileKind.Audio or FileKind.Archive || FileKinds.IsImage(file)
                ? CompressionLevel.Fastest
                : CompressionLevel.SmallestSize;
            archive.CreateEntryFromFile(file, entryName, level);
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Warn($"ZIP skipped {file}: {ex.Message}");
            return false;
        }
    }
}
