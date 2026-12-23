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
    IReadOnlyDictionary<string, string>? OutputByInput = null,
    IReadOnlyList<string>? Failed = null);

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
    string OutputExtension,
    bool Measured = false,
    bool Exact = false)
{
    /// <summary>Compressing would not make it smaller; the converter then keeps the original.</summary>
    public bool AlreadySmall => Measured && EstimatedBytes >= OrigBytes;
}

/// <summary>How one video is encoded. VideoKbps 0 = constant quality; MaxSide 0 = the size chosen in the settings; HalfRate = every second frame.</summary>
public readonly record struct VideoPlan(long VideoKbps, int AudioKbps, int MaxSide, bool HalfRate = false);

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
        ["trim"] = "برش",
        ["cover"] = "کاور ویدیو",
        ["split"] = "تقسیم به قسمت‌های زیر ۲۰ مگابایت",
        ["autosub"] = "زیرنویس خودکار فارسی",
        ["flow"] = "دستور کار",
        ["crop"] = "برش کادر",
        ["speed"] = "تغییر سرعت",
        ["join"] = "چسباندن ویدیوها",
        ["watermark"] = "واترمارک",
        ["subburn"] = "چسباندن زیرنویس روی تصویر",
        ["subsoft"] = "افزودن زیرنویس (قابل خاموش‌شدن)",
        ["pdfsplit"] = "جدا کردن صفحات PDF",
        ["pdfrotate"] = "چرخش صفحات PDF",
        ["pdfextract"] = "انتخاب و ترتیب صفحات PDF",
        ["pdflock"] = "رمزگذاری PDF",
        ["pdfunlock"] = "برداشتن رمز PDF",
        ["ocr"] = "استخراج متن (OCR)"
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
        ["print"] = "کیفیت چاپ",
        ["tg"] = "تلگرام",
        ["eitaa"] = "ایتا (زیر ۲۰ مگابایت)",
        ["wa"] = "واتس‌اپ (زیر ۱۶ مگابایت)",
        ["igstory"] = "استوری اینستاگرام ۹:۱۶",
        ["igpost"] = "پست اینستاگرام ۴:۵",
        ["igsquare"] = "مربع ۱:۱",
        ["916"] = "۹:۱۶ عمودی",
        ["45"] = "۴:۵",
        ["11"] = "۱:۱ مربع",
        ["169"] = "۱۶:۹ افقی",
        ["0.5"] = "۰٫۵× (آهسته)",
        ["1.5"] = "۱٫۵×",
        ["2"] = "۲× (تند)",
        ["std"] = "استاندارد",
        ["big"] = "درشت",
        ["box"] = "با کادر تیره",
        ["top"] = "بالای تصویر"
    };

    /// <summary>Aspect-crop presets of the crop verb mapped to <see cref="CompressionSettings.AspectMode"/>.</summary>
    public static int AspectModeOf(string? preset) => preset switch { "916" => 1, "45" => 2, "11" => 3, "169" => 4, _ => 0 };

    public static double SpeedOf(string? preset) =>
        double.TryParse(preset, NumberStyles.Float, CultureInfo.InvariantCulture, out var f) ? Math.Clamp(f, 0.5, 2.0) : 2.0;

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
    public static bool IsCombiningAction(string verb) => verb is "zip" or "pdfmerge" or "pdf" or "join";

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
            "pdfmerge" or "pdfimages" or "pdfsplit" or "pdfrotate" or "pdfextract" or "pdflock" or "pdfunlock" => ext == ".pdf",
            "trim" => video || audio,
            "crop" or "watermark" => video || (image && !isGif),
            "speed" => video || audio,
            "join" or "subburn" or "subsoft" or "cover" or "split" or "autosub" => video,
            "ocr" => (image && !isGif) || ext == ".pdf",
            "flow" => ParseAction(action).Preset is { } id ? MediaWorkflows.Find(id)?.AppliesTo(file) == true : video || audio || image,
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
        if (verb is "trim" or "cover" or "autosub") return list.Count == 1 && File.Exists(list[0]) && IsSupported(list[0], verb);
        if (verb == "join") return list.Count(f => File.Exists(f) && IsSupported(f, verb)) >= 2;
        if (verb == "pdfextract") return list.Count(f => File.Exists(f) && DocumentTools.IsPdf(f)) == 1;
        if (verb is "subburn" or "subsoft")
        {
            var videos = list.Where(f => File.Exists(f) && IsSupported(f, verb)).ToList();
            return videos.Count > 0 && videos.Any(v => SubtitleTools.FindFor(v, list.ToList(), videos.Count) != null);
        }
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
            // social networks (video and image)
            case "tg": o.ResolutionMode = 2; o.QualityPercent = 68; o.TargetVideoSizeMb = 0; o.VideoCodec = 0; o.ImageFormatMode = 2; o.AudioKbps = 128; break;
            // 19 MB of 1024x1024 bytes is 19.9 million bytes: below 20 however the messenger counts.
            case "eitaa": o.ResolutionMode = 1; o.QualityPercent = 74; o.TargetVideoSizeMb = 19; o.VideoCodec = 0; o.ImageFormatMode = 2; o.AudioFormatMode = 0; o.AudioKbps = 128; o.LimitAudio = true; o.DocumentLevel = 1; break;
            case "wa": o.LimitAudio = true; o.ResolutionMode = 2; o.QualityPercent = 64; o.TargetVideoSizeMb = 15; o.VideoCodec = 0; o.ImageFormatMode = 2; o.AudioKbps = 96; break;
            case "igstory": o.AspectMode = 1; o.ResolutionMode = 1; o.QualityPercent = 80; o.TargetVideoSizeMb = 0; o.VideoCodec = 0; o.ImageFormatMode = 2; break;
            case "igpost": o.AspectMode = 2; o.ResolutionMode = 9; o.QualityPercent = 80; o.TargetVideoSizeMb = 0; o.VideoCodec = 0; o.ImageFormatMode = 2; break;
            case "igsquare": o.AspectMode = 3; o.ResolutionMode = 10; o.QualityPercent = 80; o.TargetVideoSizeMb = 0; o.VideoCodec = 0; o.ImageFormatMode = 2; break;
            default:
                if (preset.StartsWith("u.", StringComparison.Ordinal)
                    && FindCustomPreset(preset[2..]) is { } custom)
                    o = custom.Settings.Clone();
                break;
        }
        return o;
    }

    public static CustomPreset? FindCustomPreset(string id) =>
        SettingsService.Current.CustomPresets.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Crop filter that cuts the frame to a fixed aspect ratio around the centre (no black bars):
    /// 1=9:16, 2=4:5, 3=1:1, 4=16:9. Empty for 0.
    /// </summary>
    public static string AspectCropFilter(int aspectMode)
    {
        var (n, d) = aspectMode switch { 1 => (9, 16), 2 => (4, 5), 3 => (1, 1), 4 => (16, 9), _ => (0, 0) };
        if (n == 0) return string.Empty;
        return $"crop='trunc(min(iw,ih*{n}/{d})/2)*2':'trunc(min(ih,iw*{d}/{n})/2)*2'";
    }

    private static string JoinFilters(params string[] filters) => string.Join(",", filters.Where(f => !string.IsNullOrEmpty(f)));

    // ------------------------------------------------------------------ dimensions & estimates

    /// <summary>محاسبه دقیق ابعاد خروجی با حفظ نسبت تصویر (پشتیبانی کامل از حالت عمودی و افقی بدون بزرگ‌نمایی اضافی).</summary>
    public static (int OutW, int OutH) ComputeTargetDimensions(int origW, int origH, FileKind kind, CompressionSettings opts)
    {
        if (origW <= 0 || origH <= 0) return (0, 0);

        double outW = origW;
        double outH = origH;

        var (an, ad) = opts.AspectMode switch { 1 => (9.0, 16.0), 2 => (4.0, 5.0), 3 => (1.0, 1.0), 4 => (16.0, 9.0), _ => (0.0, 0.0) };
        if (an > 0)
        {
            double cw = Math.Min(outW, outH * an / ad);
            double ch = Math.Min(outH, outW * ad / an);
            outW = cw;
            outH = ch;
        }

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
        9 => 1350,
        10 => 1080,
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

    /// <summary>
    /// Bitrates for a size limit. A video that is already below the limit is compressed by quality (aiming at the
    /// limit would blow it up), and when the limit leaves too few bits per pixel the picture is made smaller, because
    /// a sharp small picture looks better than a large one full of blocks.
    /// </summary>
    public static VideoPlan PlanVideo(CompressionSettings opts, MediaMeta meta, MediaStreams? streams)
    {
        int audio = opts.EffectiveAudioKbps;
        double duration = meta.DurationSeconds > 0 ? meta.DurationSeconds : streams?.DurationSeconds ?? 0;
        long limit = opts.TargetVideoSizeMb * 1024L * 1024L;
        if (limit <= 0 || duration <= 1.0 || (meta.SizeBytes > 0 && meta.SizeBytes <= limit)) return new VideoPlan(0, audio, 0);

        // 5 kbps: the index an MP4 keeps for every picture and sound packet.
        double total = Math.Max(1, limit * 8.0 * 0.97 * Math.Clamp(opts.BitrateScale, 0.2, 1) / duration / 1000.0 - 5);
        if (streams is { HasVideo: true, HasAudio: false }) audio = 0;
        else if (total < 100) audio = Math.Min(audio, 24);
        else if (total < 320) audio = Math.Min(audio, total < 180 ? 32 : 64);
        else if (total < 700) audio = Math.Min(audio, 96);
        long video = (long)Math.Clamp(total - audio, 30, 12000);

        int maxSide = 0;
        bool half = false;
        var (w, h) = ComputeTargetDimensions(meta.Width, meta.Height, FileKind.Video, opts);
        if (w > 0 && h > 0)
        {
            double bitsPerPixel = opts.VideoCodec == 1 ? 0.018 : 0.028;
            double rate = streams is { Fps: > 1 } ? Math.Clamp(streams.Fps, 10, 120) : 30;
            // Smooth 50/60 fps costs almost twice the bits: give it up before giving up sharpness.
            if (rate > 40 && video * 1000.0 / (w * (double)h * rate) < bitsPerPixel * 1.6) { half = true; rate /= 2; }
            foreach (int side in new[] { int.MaxValue, 1920, 1600, 1280, 1024, 854, 640, 480, 360 })
            {
                double f = Math.Min(1, side / (double)Math.Max(w, h));
                if (f < 1) maxSide = side;
                if (video * 1000.0 / (w * f * h * f * rate) >= bitsPerPixel) break;
            }
        }
        return new VideoPlan(video, audio, maxSide, half);
    }

    /// <summary>تخمین فوری حجم و ابعاد خروجی؛ مقدار دقیق را <see cref="CompressionEstimator"/> اندازه می‌گیرد.</summary>
    public static CompressionEstimate EstimateCompressedOutput(string path, MediaMeta meta, CompressionSettings opts, MediaStreams? streams = null)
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
            var plan = PlanVideo(opts, meta with { SizeBytes = origBytes }, streams);
            int audioKbps = streams is { HasVideo: true, HasAudio: false } ? 0 : plan.AudioKbps;
            double codecFactor = opts.VideoCodec == 1 ? 0.6 : 1.0;

            if (plan.VideoKbps > 0)
            {
                estBytes = (long)((plan.VideoKbps + audioKbps) * 1000.0 / 8.0 * meta.DurationSeconds);
                if (plan.MaxSide > 0)
                {
                    double w = outW, h = outH;
                    ScaleToMaxLongSide(ref w, ref h, plan.MaxSide);
                    (outW, outH) = ((int)(w / 2) * 2, (int)(h / 2) * 2);
                }
            }
            else if (opts.TargetVideoSizeMb > 0 && meta.DurationSeconds <= 1.0)
                estBytes = Math.Min(origBytes, opts.TargetVideoSizeMb * 1024L * 1024L);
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
                estBytes = Math.Max(8192, (long)((opts.AudioKbpsFor(meta.DurationSeconds) * 1000.0 / 8.0) * meta.DurationSeconds));
            else
                estBytes = Math.Max(8192, (long)(origBytes * 0.55));
        }
        else if (DocumentTools.IsPdf(path) || DocumentTools.IsOffice(path))
        {
            double ratio = opts.DocumentLevel switch { 0 => 0.85, 1 => 0.6, _ => 0.4 };
            estBytes = (long)(origBytes * ratio);
        }

        // The converter never keeps a result that is larger than the original.
        if (origBytes > 0) estBytes = Math.Min(estBytes, origBytes);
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
                    // JPG has no animation: a moving GIF would be reduced to its first picture.
                    if (inExt == ".gif") return (".webp", "_small");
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
            case "pdfsplit": return (string.Empty, "_split");
            case "split": return (string.Empty, "_parts");
            case "pdfrotate": return (".pdf", "_rotated");
            case "pdfextract": return (".pdf", "_selected");
            case "pdflock": return (".pdf", "_locked");
            case "pdfunlock": return (".pdf", "_unlocked");
            case "ocr": return (".txt", "_text");
            case "jpg" or "png" when kind == FileKind.Video: return ("." + verb, "_frame");
            case "crop":
            case "watermark":
                string suffix = verb == "crop" ? "_crop" : "_wm";
                return kind == FileKind.Video
                    ? (VideoContainersKept.Contains(inExt) ? inExt : ".mp4", suffix)
                    : (KeptImageExt(inExt), suffix);
            case "speed":
                return kind == FileKind.Video
                    ? (VideoContainersKept.Contains(inExt) ? inExt : ".mp4", "_speed")
                    : (AudioExtensionsKept.Contains(inExt) ? inExt : ".mp3", "_speed");
            case "subburn": return (inExt is ".mp4" or ".mov" or ".mkv" or ".m4v" ? inExt : ".mp4", "_sub");
            case "subsoft": return (inExt is ".mp4" or ".mov" or ".mkv" or ".m4v" ? inExt : ".mkv", "_sub");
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
                args.AddRange(new[] { "-map", "0:v:0", "-map", "0:a?" });
                args.AddRange(opts.HardwareEncoder is { } hw && hw.StartsWith("h264", StringComparison.Ordinal)
                    ? HardwareEncoders.Args(hw, 22, 0)
                    : new List<string> { "-c:v", "libx264", "-preset", "fast", "-crf", "22", "-pix_fmt", "yuv420p" });
                args.AddRange(new[] { "-vf", "scale=trunc(iw/2)*2:trunc(ih/2)*2", "-c:a", "aac", "-b:a", "160k", "-movflags", "+faststart" });
                break;

            case "crop":
            {
                string crop = AspectCropFilter(AspectModeOf(ParseAction(action).Preset));
                if (videoInput)
                {
                    args.AddRange(new[] { "-map", "0:v:0", "-map", "0:a?", "-vf", crop });
                    args.AddRange(VideoEncodeArgs(outExt, crf: 19, opts.HardwareEncoder));
                    args.AddRange(new[] { "-c:a", "copy" });
                    if (outExt is ".mp4" or ".mov" or ".m4v") args.AddRange(new[] { "-movflags", "+faststart" });
                }
                else
                {
                    args.AddRange(new[] { "-vf", outExt == ".jpg" && AlphaImageExtensions.Contains(inExt) ? crop + "," + FlattenFilter : crop });
                    args.AddRange(ImageEncodeArgs(outExt));
                }
                break;
            }

            case "speed":
            {
                double f = SpeedOf(ParseAction(action).Preset);
                string fs = f.ToString("0.###", CultureInfo.InvariantCulture);
                if (videoInput)
                {
                    args.AddRange(new[] { "-map", "0:v:0", "-map", "0:a?", "-filter:v", $"setpts=PTS/{fs}", "-filter:a", $"atempo={fs}" });
                    args.AddRange(VideoEncodeArgs(outExt, crf: 20, opts.HardwareEncoder));
                    args.AddRange(outExt == ".webm" ? new[] { "-c:a", "libopus", "-b:a", "128k" } : new[] { "-c:a", "aac", "-b:a", "160k" });
                    if (outExt is ".mp4" or ".mov" or ".m4v") args.AddRange(new[] { "-movflags", "+faststart" });
                }
                else
                {
                    args.AddRange(new[] { "-vn", "-filter:a", $"atempo={fs}" });
                    args.AddRange(AudioEncodeArgs(outExt, 0));
                }
                break;
            }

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

    /// <summary>Settings of one watermark run (logo image and/or text drawn with Vazirmatn).</summary>
    public sealed record WatermarkSpec(string? LogoPath, string? TextFileName, string? FontFileName, int Position, int Opacity, int SizePercent,
        double LogoX = 1, double LogoY = 1, double TextX = 1, double TextY = 0.86, int TextSizePercent = 0, string TextColorHex = "#FFFFFF", bool Shadow = true);

    /// <summary>Position 5: logo and text are placed freely (fractions of the free space inside the safe margin; 0.5 = centre).</summary>
    public const int WatermarkCustomPosition = 5;

    public static bool IsHexColor(string? s) =>
        s is { Length: 7 } && s[0] == '#' && s.Skip(1).All(Uri.IsHexDigit);

    /// <summary>Safe margin shared by the FFmpeg graph and the on-screen preview (3% of the width, at least 8 px).</summary>
    public static int WatermarkMargin(int frameWidth) => Math.Max(8, (int)Math.Round(frameWidth * 0.03));

    /// <summary>Text height in pixels for a frame width (same formula in the preview and the export).</summary>
    public static int WatermarkFontSize(int frameWidth, int sizePercent, int textSizePercent) =>
        Math.Max(14, (int)Math.Round(frameWidth * Math.Clamp(textSizePercent > 0 ? textSizePercent : sizePercent, 4, 50) / 400.0));

    private static string Frac(double v) => Math.Clamp(double.IsFinite(v) ? v : 0.5, 0, 1).ToString("0.####", CultureInfo.InvariantCulture);

    /// <summary>
    /// Watermark arguments. Text and font are passed by file name relative to the working directory, so no
    /// Windows path ever has to be escaped inside the filter graph.
    /// </summary>
    public static List<string> BuildWatermarkArguments(string input, string output, WatermarkSpec wm, int frameWidth, bool isVideo, string? hardwareEncoder = null)
    {
        string outExt = Path.GetExtension(output).ToLowerInvariant();
        string inExt = Path.GetExtension(input).ToLowerInvariant();
        int w = frameWidth > 0 ? frameWidth : 1280;
        int margin = WatermarkMargin(w);
        double alpha = Math.Clamp(wm.Opacity, 10, 100) / 100.0;
        string a = alpha.ToString("0.##", CultureInfo.InvariantCulture);
        string m = margin.ToString(CultureInfo.InvariantCulture);
        bool logo = !string.IsNullOrEmpty(wm.LogoPath) && File.Exists(wm.LogoPath);

        var args = new List<string> { "-hide_banner", "-nostdin", "-y", "-i", input };
        if (logo) args.AddRange(new[] { "-i", wm.LogoPath! });

        string chain = isVideo ? "[0:v]scale=trunc(iw/2)*2:trunc(ih/2)*2" : "[0:v]null";
        if (!isVideo && outExt == ".jpg" && AlphaImageExtensions.Contains(inExt)) chain = "[0:v]" + FlattenFilter;
        var graph = new List<string> { chain + "[base]" };
        string current = "[base]";

        if (logo)
        {
            int logoW = Math.Max(16, (int)Math.Round(w * Math.Clamp(wm.SizePercent, 4, 50) / 100.0));
            var (x, y) = wm.Position switch
            {
                WatermarkCustomPosition => ($"{m}+(main_w-overlay_w-2*{m})*{Frac(wm.LogoX)}", $"{m}+(main_h-overlay_h-2*{m})*{Frac(wm.LogoY)}"),
                0 => (m, m),
                1 => ($"main_w-overlay_w-{m}", m),
                2 => (m, $"main_h-overlay_h-{m}"),
                4 => ("(main_w-overlay_w)/2", "(main_h-overlay_h)/2"),
                _ => ($"main_w-overlay_w-{m}", $"main_h-overlay_h-{m}")
            };
            graph.Add($"[1:v]scale={logoW}:-1,format=rgba,colorchannelmixer=aa={a}[logo]");
            graph.Add($"{current}[logo]overlay={x}:{y}:format=auto[lg]");
            current = "[lg]";
        }
        if (!string.IsNullOrEmpty(wm.TextFileName) && !string.IsNullOrEmpty(wm.FontFileName))
        {
            int fontSize = WatermarkFontSize(w, wm.SizePercent, wm.TextSizePercent);
            int pos = wm.Position;
            if (logo && pos != WatermarkCustomPosition)
            {
                pos = pos is 0 or 2 ? pos + 1 : pos - 1; // keep text beside the logo
                if (wm.Position == 4) pos = 3;
            }
            var (x, y) = pos switch
            {
                WatermarkCustomPosition => ($"{m}+(w-tw-2*{m})*{Frac(wm.TextX)}", $"{m}+(h-th-2*{m})*{Frac(wm.TextY)}"),
                0 => (m, m),
                1 => ($"w-tw-{m}", m),
                2 => (m, $"h-th-{m}"),
                4 => ("(w-tw)/2", "(h-th)/2"),
                _ => ($"w-tw-{m}", $"h-th-{m}")
            };
            string color = IsHexColor(wm.TextColorHex) ? "0x" + wm.TextColorHex[1..] : "white";
            string shadow = Math.Max(1, fontSize / 16).ToString(CultureInfo.InvariantCulture);
            graph.Add($"{current}drawtext=fontfile={wm.FontFileName}:textfile={wm.TextFileName}:fontsize={fontSize}:fontcolor={color}@{a}" +
                      (wm.Shadow ? $":shadowcolor=black@{(alpha * 0.6).ToString("0.##", CultureInfo.InvariantCulture)}:shadowx={shadow}:shadowy={shadow}" : "") +
                      $":x={x}:y={y}[tx]");
            current = "[tx]";
        }

        args.AddRange(new[] { "-filter_complex", string.Join(";", graph), "-map", current });
        if (isVideo)
        {
            args.AddRange(new[] { "-map", "0:a?" });
            args.AddRange(VideoEncodeArgs(outExt, crf: 19, hardwareEncoder));
            args.AddRange(new[] { "-c:a", "copy" });
            if (outExt is ".mp4" or ".mov" or ".m4v") args.AddRange(new[] { "-movflags", "+faststart" });
        }
        else args.AddRange(ImageEncodeArgs(outExt));
        args.AddRange(new[] { "-progress", "pipe:1", "-nostats", output });
        return args;
    }

    /// <summary>
    /// Subtitles: burn (drawn into the picture with Vazirmatn, sub file and fonts relative to the working
    /// directory) or soft (added as a track that players can switch off; no re-encoding).
    /// </summary>
    public static List<string> BuildSubtitleArguments(string input, string output, string subtitleFile, bool burn, string forceStyle, string? hardwareEncoder = null)
    {
        string outExt = Path.GetExtension(output).ToLowerInvariant();
        var args = new List<string> { "-hide_banner", "-nostdin", "-y", "-i", input };
        if (burn)
        {
            args.AddRange(new[] { "-map", "0:v:0", "-map", "0:a?",
                "-vf", $"subtitles={subtitleFile}:fontsdir=fonts:force_style='{forceStyle}',scale=trunc(iw/2)*2:trunc(ih/2)*2" });
            args.AddRange(VideoEncodeArgs(outExt, crf: 19, hardwareEncoder));
            args.AddRange(new[] { "-c:a", "aac", "-b:a", "192k" });
        }
        else
        {
            args.AddRange(new[] { "-i", subtitleFile });
            if (outExt == ".mkv")
                args.AddRange(new[] { "-map", "0", "-map", "1:0", "-c", "copy" });
            else
                args.AddRange(new[] { "-map", "0:v", "-map", "0:a?", "-map", "1:0", "-c:v", "copy", "-c:a", "copy", "-c:s", "mov_text",
                    "-metadata:s:s:0", "language=per", "-disposition:s:0", "default" });
        }
        if (outExt is ".mp4" or ".mov" or ".m4v") args.AddRange(new[] { "-movflags", "+faststart" });
        args.AddRange(new[] { "-progress", "pipe:1", "-nostats", output });
        return args;
    }

    /// <summary>
    /// Joins videos in order. Identical streams are concatenated without re-encoding (concat demuxer, list
    /// file); otherwise every clip is scaled/padded to the first one's frame and re-encoded, with silence
    /// generated for clips that have no sound.
    /// </summary>
    public static List<string> BuildJoinArguments(IReadOnlyList<(string Path, MediaStreams Streams)> clips, string output, string listFile, string? hardwareEncoder = null)
    {
        var args = new List<string> { "-hide_banner", "-nostdin", "-y" };
        var first = clips[0].Streams;
        bool identical = clips.All(c => c.Streams.VideoCodec == first.VideoCodec && c.Streams.AudioCodec == first.AudioCodec
                                        && c.Streams.Width == first.Width && c.Streams.Height == first.Height && c.Streams.HasVideo);
        string outExt = Path.GetExtension(output).ToLowerInvariant();
        if (identical)
        {
            args.AddRange(new[] { "-f", "concat", "-safe", "0", "-i", listFile, "-map", "0", "-c", "copy" });
            if (outExt is ".mp4" or ".mov" or ".m4v") args.AddRange(new[] { "-movflags", "+faststart" });
            args.AddRange(new[] { "-progress", "pipe:1", "-nostats", output });
            return args;
        }

        int w = Math.Max(2, (first.Width > 0 ? first.Width : 1280) / 2 * 2);
        int h = Math.Max(2, (first.Height > 0 ? first.Height : 720) / 2 * 2);
        foreach (var c in clips) args.AddRange(new[] { "-i", c.Path });
        int silentIndex = clips.Count;
        foreach (var c in clips.Where(c => c.Streams.AudioCodec == null))
        {
            string d = Math.Max(0.1, c.Streams.DurationSeconds).ToString("0.###", CultureInfo.InvariantCulture);
            args.AddRange(new[] { "-f", "lavfi", "-t", d, "-i", "anullsrc=r=48000:cl=stereo" });
        }

        var graph = new List<string>();
        var concatInputs = new System.Text.StringBuilder();
        int nextSilent = silentIndex;
        for (int i = 0; i < clips.Count; i++)
        {
            graph.Add($"[{i}:v]scale={w}:{h}:force_original_aspect_ratio=decrease,pad={w}:{h}:(ow-iw)/2:(oh-ih)/2,setsar=1,fps=30,format=yuv420p[v{i}]");
            string audioSrc = clips[i].Streams.AudioCodec != null ? $"[{i}:a]" : $"[{nextSilent++}:a]";
            graph.Add($"{audioSrc}aresample=48000,aformat=channel_layouts=stereo[a{i}]");
            concatInputs.Append($"[v{i}][a{i}]");
        }
        graph.Add($"{concatInputs}concat=n={clips.Count}:v=1:a=1[v][a]");
        args.AddRange(new[] { "-filter_complex", string.Join(";", graph), "-map", "[v]", "-map", "[a]" });
        args.AddRange(VideoEncodeArgs(outExt, crf: 20, hardwareEncoder));
        args.AddRange(outExt == ".webm" ? new[] { "-c:a", "libopus", "-b:a", "128k" } : new[] { "-c:a", "aac", "-b:a", "160k" });
        if (outExt is ".mp4" or ".mov" or ".m4v") args.AddRange(new[] { "-movflags", "+faststart" });
        args.AddRange(new[] { "-progress", "pipe:1", "-nostats", output });
        return args;
    }

    /// <summary>Concat-demuxer list ('…' quoted, single quotes escaped as '\'').</summary>
    public static string BuildConcatList(IEnumerable<string> files) =>
        string.Join("\n", files.Select(f => "file '" + f.Replace("'", "'\\''") + "'")) + "\n";

    private static IEnumerable<string> VideoEncodeArgs(string outExt, int crf, string? hardwareEncoder = null)
    {
        if (hardwareEncoder != null && outExt != ".webm" && hardwareEncoder.StartsWith("h264", StringComparison.Ordinal))
            return HardwareEncoders.Args(hardwareEncoder, crf, 0);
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

    private const double TwoPassMaxSeconds = 40 * 60;

    /// <summary>
    /// Splits a size-limited software encode in two: the first run only measures the video, the second spends the bits
    /// where they are needed. Null when the arguments are for anything else.
    /// </summary>
    /// <remarks>The statistics are named relative to the working directory: x265 cannot take a path with a colon.</remarks>
    internal static (List<string> First, List<string> Second)? TwoPass(IReadOnlyList<string> args)
    {
        int codec = args.ToList().IndexOf("-c:v");
        if (codec < 0 || !args.Contains("-b:v") || args[codec + 1] is not ("libx264" or "libx265")) return null;
        List<string> Pass(int n)
        {
            var a = args.ToList();
            int p = a.IndexOf("-x265-params");
            if (p >= 0) a[p + 1] += $":pass={n}:stats=pass.log";
            else a.InsertRange(codec + 2, ["-pass", n.ToString(CultureInfo.InvariantCulture), "-passlogfile", "pass"]);
            return a;
        }
        var first = Pass(1);
        foreach (var option in new[] { "-c:a", "-b:a", "-movflags" })
            if (first.IndexOf(option) is >= 0 and var i) first.RemoveRange(i, 2);
        if (first.IndexOf("0:a?") is > 0 and var sound) first.RemoveRange(sound - 1, 2);
        first[^1] = "NUL";
        first.InsertRange(first.Count - 1, ["-an", "-f", "null"]);
        return (first, Pass(2));
    }

    /// <summary>One encode, in two passes when the size is limited.</summary>
    internal static async Task<(bool Ok, string Error)> EncodeAsync(string ffmpeg, List<string> args, Action<double> report, CancellationToken ct, double expected)
    {
        if (TwoPass(args) is not { } passes) return await RunFfmpegAsync(ffmpeg, args, report, ct, expected);
        string work = Path.Combine(Path.GetTempPath(), "Negarkhaneh", "pass_" + Guid.NewGuid().ToString("N")[..10]);
        try
        {
            Directory.CreateDirectory(work);
            var first = await RunFfmpegAsync(ffmpeg, passes.First, f => report(f * 0.35), ct, expected, work);
            if (first.Ok) return await RunFfmpegAsync(ffmpeg, passes.Second, f => report(0.35 + f * 0.65), ct, expected, work);
            AppLog.Warn("Measuring pass failed, encoding in one: " + first.Error);
            return await RunFfmpegAsync(ffmpeg, args, report, ct, expected);
        }
        finally { try { Directory.Delete(work, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } }
    }

    private static void BuildCompressArguments(
        List<string> args, FileKind kind, string input, string output, CompressionSettings opts, MediaMeta meta, MediaStreams? streams)
    {
        if (kind == FileKind.Video)
        {
            var plan = PlanVideo(opts, meta, streams);
            string scaleExpr = JoinFilters(AspectCropFilter(opts.AspectMode), plan.MaxSide > 0 ? LongSideFilter(plan.MaxSide, isVideo: true) : BuildScaleFilter(opts.ResolutionMode, isVideo: true));
            if (plan.HalfRate) scaleExpr = JoinFilters($"fps={(streams!.Fps / 2).ToString("0.###", CultureInfo.InvariantCulture)}", scaleExpr);
            int audioKbps = Math.Max(24, plan.AudioKbps);
            bool hevc = opts.VideoCodec == 1;
            string? hw = opts.HardwareEncoder;
            if (hw != null && hw.StartsWith("hevc", StringComparison.Ordinal) != hevc) hw = null; // wrong codec family: use the CPU
            // With a size limit every bit counts: the CPU looks at the whole video first and gives busy scenes more.
            // Only very long videos stay on the GPU, where that would take too long.
            if (plan.VideoKbps > 0 && meta.DurationSeconds <= TwoPassMaxSeconds) hw = null;

            args.AddRange(new[] { "-map", "0:v:0", "-map", "0:a?" });

            long videoKbps = plan.VideoKbps;
            int crf = hevc ? Math.Clamp(opts.EffectiveVideoCrf + 4, 20, 40) : opts.EffectiveVideoCrf;

            if (hw != null)
            {
                // GPU: much faster; a little less efficient per bit, so the bitrate cap gets a small margin.
                args.AddRange(HardwareEncoders.Args(hw, crf, videoKbps > 0 ? (long)(videoKbps * 0.95) : 0));
            }
            else
            {
                args.AddRange(hevc
                    ? new[] { "-c:v", "libx265", "-preset", "medium", "-tag:v", "hvc1", "-pix_fmt", "yuv420p", "-x265-params", "log-level=error" }
                    : new[] { "-c:v", "libx264", "-preset", "medium", "-pix_fmt", "yuv420p" });
                if (videoKbps > 0)
                    args.AddRange(new[]
                    {
                        "-b:v", $"{videoKbps}k",
                        "-maxrate", $"{videoKbps * 5 / 2}k",
                        "-bufsize", $"{videoKbps * 5}k"
                    });
                else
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
            args.AddRange(AudioEncodeArgs(Path.GetExtension(output).ToLowerInvariant(), opts.AudioKbpsFor(meta.DurationSeconds)));
            return;
        }

        // Image compression
        string inExt = Path.GetExtension(input).ToLowerInvariant();
        string outExt = Path.GetExtension(output).ToLowerInvariant();
        string? imgScale = JoinFilters(AspectCropFilter(opts.AspectMode), BuildScaleFilter(opts.ResolutionMode, isVideo: false));
        if (outExt == ".jpg" && AlphaImageExtensions.Contains(inExt))
            imgScale = string.IsNullOrEmpty(imgScale) ? FlattenFilter : imgScale + "," + FlattenFilter;
        if (!string.IsNullOrEmpty(imgScale))
            args.AddRange(new[] { "-vf", imgScale });

        if (inExt == ".gif" && outExt == ".webp")
        {
            args.AddRange(new[] { "-c:v", "libwebp", "-quality", opts.QualityPercent.ToString(CultureInfo.InvariantCulture), "-loop", "0" }); // every frame
        }
        else if (outExt == ".webp")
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

        return LongSideFilter(maxSide, isVideo);
    }

    /// <summary>مقیاس‌دهی روی ضلع بزرگ‌تر (هم برای عمودی و هم برای افقی، بدون بزرگ‌نمایی فایل‌های کوچک)</summary>
    private static string LongSideFilter(int maxSide, bool isVideo)
    {
        return isVideo
            ? $"scale='if(gte(iw,ih),trunc(min({maxSide},iw)/2)*2,-2)':'if(gte(iw,ih),-2,trunc(min({maxSide},ih)/2)*2)'"
            : $"scale='if(gte(iw,ih),min({maxSide},iw),-1)':'if(gte(iw,ih),-1,min({maxSide},ih))'";
    }

    // ------------------------------------------------------------------ running

    /// <param name="secret">Password for pdflock / pdfunlock; kept out of the action string so it never reaches the log.</param>
    public async Task<ConversionResult> ConvertFilesAsync(
        IEnumerable<string> items,
        string action,
        IProgress<ConversionProgress>? progress = null,
        CancellationToken ct = default,
        CompressionSettings? compressionOverride = null,
        string? secret = null)
    {
        var (verb, preset) = ParseAction(action);
        var compOpts = ApplyPreset(compressionOverride ?? SettingsService.Current.Compression, preset);
        var inputList = items.Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
        if (inputList.Count == 0)
            return new ConversionResult(false, "فایلی انتخاب نشده است.", Array.Empty<string>());

        try
        {
            if (verb == "flow")
                return await WorkflowRunner.RunAsync(this, inputList, preset, progress, ct);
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
            if (verb is "pdflock" or "pdfunlock" && string.IsNullOrEmpty(secret))
                return new ConversionResult(false, "رمز وارد نشده است.", Array.Empty<string>());
            if (verb == "pdfextract" && string.IsNullOrWhiteSpace(secret))
                return new ConversionResult(false, "شمارهٔ صفحه‌ها وارد نشده است.", Array.Empty<string>());

            bool needsFfmpeg = files.Any(f => NeedsFfmpeg(verb, f));
            string? ffmpegPath = FfmpegManager.GetFfmpegPath();
            if (needsFfmpeg && ffmpegPath == null)
                return new ConversionResult(false, "FFmpeg یافت نشد! از داشبورد ← تنظیمات، دکمه «نصب خودکار FFmpeg» را بزنید.", Array.Empty<string>());

            if (needsFfmpeg && SettingsService.Current.HardwareEncoding && files.Any(FileKinds.IsVideo)
                && verb is "compress" or "mp4" or "mov" or "crop" or "speed" or "watermark" or "subburn" or "join")
            {
                try { compOpts.HardwareEncoder = await HardwareEncoders.ChooseAsync(ffmpegPath!, hevc: verb == "compress" && compOpts.VideoCodec == 1, ct); }
                catch (Exception ex) when (ex is not OperationCanceledException) { AppLog.Warn("GPU probe failed: " + ex.Message); }
            }

            if (verb == "join")
                return await RunJoinAsync(files, ffmpegPath!, compOpts, progress, ct);

            var context = new JobContext(inputList, files.Count(FileKinds.IsVideo), secret);
            var outputs = new List<(int Index, string Path)>();
            var outputMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var errors = new List<string>();
            var failed = new List<string>();
            int alreadySmall = 0;
            long origTotal = 0;
            long outTotal = 0;
            int completed = 0;
            var stateLock = new object();

            // Images are quick and single-threaded in FFmpeg: run a few side by side. Video already uses every core.
            bool parallel = files.Count > 2 && verb is not ("ocr" or "pdfsplit") && files.All(f => FileKinds.FromExtension(Path.GetExtension(f)) == FileKind.Image);
            int degree = parallel ? Math.Clamp(Environment.ProcessorCount / 2, 2, 4) : 1;
            using var gate = new SemaphoreSlim(degree, degree);

            async Task RunOne(int index)
            {
                await gate.WaitAsync(ct);
                try
                {
                    ct.ThrowIfCancellationRequested();
                    string file = files[index];
                    void Report(double f)
                    {
                        if (degree > 1) return; // parallel runs report per finished file
                        progress?.Report(new ConversionProgress(index, files.Count, Path.GetFileName(file), f));
                    }
                    Report(0);

                    string output;
                    lock (stateLock)
                    {
                        output = verb is "pdfimages" or "pdfsplit" or "split"
                            ? GetUniquePath(Path.Combine(Path.GetDirectoryName(file)!, Path.GetFileNameWithoutExtension(file) + (verb == "pdfsplit" ? "_split" : verb == "split" ? "_parts" : "_pages")))
                            : GetOutputPath(file, action, compOpts);
                        // reserve the name so a parallel run never picks the same one
                        if (degree > 1) { try { File.WriteAllBytes(output, Array.Empty<byte>()); } catch { } }
                    }

                    bool ok;
                    string error;
                    try
                    {
                        (ok, error) = await ProcessOneAsync(verb, action, file, output, compOpts, ffmpegPath, Report, context, ct);
                    }
                    catch (OperationCanceledException)
                    {
                        TryDelete(output);
                        throw;
                    }

                    bool isDir = verb is "pdfimages" or "pdfsplit" or "split";
                    bool produced = ok && (isDir ? Directory.Exists(output) : File.Exists(output) && new FileInfo(output).Length > 0);
                    if (produced && verb == "compress" && File.Exists(output) && new FileInfo(output).Length >= new FileInfo(file).Length)
                    {
                        // Already optimal: never hand back a "compressed" file that is bigger than the original.
                        TryDelete(output);
                        lock (stateLock) alreadySmall++;
                    }
                    else if (produced)
                    {
                        lock (stateLock)
                        {
                            outputs.Add((index, output));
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
                        }

                        // Frames, page images, extracted text and new copies are extras, never a replacement for the file.
                        bool derivative = verb is "pdfimages" or "pdfsplit" or "split" or "pdfextract" or "pdflock" or "ocr"
                                          || (FileKinds.IsVideo(file) && verb is "jpg" or "png");
                        if (MoveOriginalsToRecycleBin && !derivative)
                        {
                            try { FileSystem.DeleteFile(file, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin); }
                            catch (Exception ex) { AppLog.Warn($"Could not recycle {file}: {ex.Message}"); }
                        }
                    }
                    else
                    {
                        if (isDir) { try { if (Directory.Exists(output)) Directory.Delete(output, true); } catch { } }
                        else TryDelete(output);
                        lock (stateLock)
                        {
                            errors.Add($"{Path.GetFileName(file)}: {error}");
                            failed.Add(file);
                        }
                        AppLog.Warn($"Action {verb} failed for {file}: {error}");
                    }

                    int done = Interlocked.Increment(ref completed);
                    if (degree > 1) progress?.Report(new ConversionProgress(done, files.Count, Path.GetFileName(file), 0));
                    else Report(1);
                }
                finally { gate.Release(); }
            }

            if (degree > 1) await Task.WhenAll(Enumerable.Range(0, files.Count).Select(RunOne));
            else for (int i = 0; i < files.Count; i++) await RunOne(i);

            var orderedOutputs = outputs.OrderBy(o => o.Index).Select(o => o.Path).ToList();
            if (orderedOutputs.Count == 0)
            {
                if (alreadySmall > 0 && errors.Count == 0)
                    return new ConversionResult(true, alreadySmall == 1
                        ? "این فایل از قبل بهینه است؛ کوچک‌تر نشد و دست‌نخورده ماند."
                        : $"{alreadySmall} فایل از قبل بهینه بودند و دست‌نخورده ماندند.", orderedOutputs, outputMap);
                return new ConversionResult(false, "عملیات ناموفق بود. " + (errors.FirstOrDefault() ?? string.Empty), orderedOutputs, outputMap, failed);
            }

            string msg = $"{orderedOutputs.Count} از {files.Count} فایل با موفقیت پردازش شد ({ActionLabel(action)}).";
            if (verb == "split") msg = $"{orderedOutputs.Sum(d => Directory.GetFiles(d).Length)} قسمت زیر ۲۰ مگابایت ساخته شد؛ آن‌ها را به ترتیب شماره بفرستید.";
            if (origTotal > 0 && outTotal > 0 && verb is not ("ocr" or "pdflock" or "pdfunlock"))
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
            if (verb == "compress" && compOpts.TargetVideoSizeMb is > 0 and var mb && (compOpts.LimitAudio || orderedOutputs.Any(FileKinds.IsVideo)))
            {
                // A sender has to know before the messenger refuses the file.
                bool Over(string f) { try { return (compOpts.LimitAudio || FileKinds.IsVideo(f)) && new FileInfo(f).Length > mb * 1048576L; } catch (IOException) { return false; } }
                int big = orderedOutputs.Count(Over) + files.Count(f => !outputMap.ContainsKey(f) && !failed.Contains(f) && Over(f));
                if (big > 0) msg += $" | ⚠ {big} فایل هنوز از {(compOpts.LimitAudio ? mb + 1 : mb)} مگابایت بزرگ‌تر است؛ برای ویدیوی بلند «تقسیم به قسمت‌های زیر ۲۰ مگابایت» را بزنید";
            }
            if (errors.Count > 0)
                msg += $" | {errors.Count} خطا";

            return new ConversionResult(true, msg, orderedOutputs, outputMap, failed);
        }
        catch (OperationCanceledException)
        {
            return new ConversionResult(false, "عملیات لغو شد.", Array.Empty<string>());
        }
        catch (Exception ex)
        {
            AppLog.Error($"Conversion {verb} failed", ex);
            return new ConversionResult(false, $"خطا: {ex.Message}", Array.Empty<string>());
        }
    }

    /// <summary>Everything a single file's processing may need besides the file itself.</summary>
    internal sealed record JobContext(IReadOnlyList<string> Inputs, int VideoCount, string? Secret);

    private static readonly string[] NoFfmpegVerbs = { "zip", "zipeach", "pdf", "pdfmerge", "pdfimages", "pdfsplit", "pdfrotate", "pdfextract", "pdflock", "pdfunlock", "ocr", "shelf", "copypath" };

    public static bool NeedsFfmpeg(string verb, string file)
    {
        if (NoFfmpegVerbs.Contains(verb)) return false;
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
        if (NoFfmpegVerbs.Contains(verb)) return false;
        if (verb is "trim" or "join" or "cover" or "split" or "autosub") return true;
        return ExpandInputs(items, action).Any(f => NeedsFfmpeg(verb, f));
    }

    internal async Task<(bool Ok, string Error)> ProcessOneAsync(string verb, string action, string file, string output,
        CompressionSettings opts, string? ffmpegPath, Action<double> report, JobContext context, CancellationToken ct)
    {
        switch (verb)
        {
            case "pdfimages":
            {
                var r = await DocumentTools.PdfToImagesAsync(file, output, new Progress<double>(report), ct);
                return (r.Success, r.Error);
            }
            case "pdfsplit":
            {
                var r = await Task.Run(() => DocumentTools.SplitPdf(file, output, ct), ct);
                return (r.Success, r.Error);
            }
            case "pdfrotate":
            {
                var r = await Task.Run(() => DocumentTools.RotatePdf(file, output, 90, ct), ct);
                return (r.Success, r.Error);
            }
            case "pdfextract":
            {
                var r = await Task.Run(() => DocumentTools.ExtractPages(file, output, context.Secret ?? string.Empty, ct), ct);
                return (r.Success, r.Error);
            }
            case "pdflock":
            {
                var r = await Task.Run(() => DocumentTools.ProtectPdf(file, output, context.Secret!, ct), ct);
                return (r.Success, r.Error);
            }
            case "pdfunlock":
            {
                var r = await Task.Run(() => DocumentTools.UnlockPdf(file, output, context.Secret!, ct), ct);
                return (r.Success, r.Error);
            }
            case "ocr":
            {
                var r = await OcrService.ExtractToFileAsync(file, output, new Progress<double>(report), ct);
                return (r.Success, r.Error);
            }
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

        var result = await RunFfmpegActionAsync(verb, action, file, output, opts, ffmpegPath!, report, context, ct);
        if (!result.Ok && opts.HardwareEncoder != null && FileKinds.IsVideo(file))
        {
            // GPU encoders fail on odd sizes, old drivers or busy sessions: the CPU always works.
            AppLog.Warn($"GPU encode ({opts.HardwareEncoder}) failed, retrying on the CPU: {result.Error}");
            TryDelete(output);
            var cpu = opts.Clone();
            cpu.HardwareEncoder = null;
            result = await RunFfmpegActionAsync(verb, action, file, output, cpu, ffmpegPath!, report, context, ct);
        }
        return result;
    }

    private static async Task<(bool Ok, string Error)> RunFfmpegActionAsync(string verb, string action, string file, string output,
        CompressionSettings opts, string ffmpegPath, Action<double> report, JobContext context, CancellationToken ct)
    {
        if (verb == "split") return await VideoSplit.RunAsync(ffmpegPath, file, output, report, ct);
        var meta = MediaProbeService.GetMediaMeta(file);
        if (opts.SourceBytes > 0) meta = meta with { SizeBytes = opts.SourceBytes };

        if (verb is "watermark" or "subburn" or "subsoft")
        {
            string work = Path.Combine(Path.GetTempPath(), "Negarkhaneh", Guid.NewGuid().ToString("N")[..10]);
            try
            {
                Directory.CreateDirectory(work);
                var streams = await FfmpegProbe.ProbeAsync(ffmpegPath, file, ct);
                List<string> args;
                if (verb == "watermark")
                {
                    var s = SettingsService.Current;
                    string? textFile = null, fontFile = null;
                    if (!string.IsNullOrWhiteSpace(s.WatermarkText) && FontAssets.EnsureFontsDir() != null)
                    {
                        File.WriteAllText(Path.Combine(work, "wm.txt"), s.WatermarkText.Trim(), new System.Text.UTF8Encoding(false));
                        File.Copy(FontAssets.BoldFont, Path.Combine(work, "font.ttf"), true);
                        textFile = "wm.txt";
                        fontFile = "font.ttf";
                    }
                    string? logo = File.Exists(s.WatermarkImagePath) ? s.WatermarkImagePath : null;
                    if (logo == null && textFile == null)
                        return (false, "واترمارک تنظیم نشده است؛ متن یا لوگو را در تنظیمات ابزارهای رسانه وارد کنید.");
                    int width = streams.Width > 0 ? streams.Width : meta.Width;
                    args = BuildWatermarkArguments(file, output, new WatermarkSpec(logo, textFile, fontFile, s.WatermarkPosition, s.WatermarkOpacity, s.WatermarkSizePercent,
                            s.WatermarkLogoX, s.WatermarkLogoY, s.WatermarkTextX, s.WatermarkTextY, s.WatermarkTextSizePercent, s.WatermarkTextColorHex, s.WatermarkShadow),
                        width, FileKinds.IsVideo(file), opts.HardwareEncoder);
                }
                else
                {
                    string? sub = SubtitleTools.FindFor(file, context.Inputs, context.VideoCount);
                    if (sub == null) return (false, "فایل زیرنویس (SRT/ASS/VTT) کنار ویدیو پیدا نشد.");
                    string subName = SubtitleTools.PrepareUtf8Copy(sub, work);
                    if (verb == "subburn")
                    {
                        if (FontAssets.EnsureFontsDir() is not { } fonts) return (false, "فونت زیرنویس آماده نشد.");
                        string localFonts = Path.Combine(work, "fonts");
                        Directory.CreateDirectory(localFonts);
                        foreach (var ttf in Directory.GetFiles(fonts, "*.ttf")) File.Copy(ttf, Path.Combine(localFonts, Path.GetFileName(ttf)), true);
                        var s = SettingsService.Current;
                        string style = SubtitleTools.ForceStyle(ParseAction(action).Preset ?? "std", s.SubtitleFontSize, s.SubtitleColorHex);
                        args = BuildSubtitleArguments(file, output, subName, burn: true, style, opts.HardwareEncoder);
                    }
                    else args = BuildSubtitleArguments(file, output, Path.Combine(work, subName), burn: false, string.Empty);
                }
                return await RunFfmpegAsync(ffmpegPath, Tune(args, opts), report, ct, streams.DurationSeconds, workingDir: work);
            }
            finally
            {
                try { Directory.Delete(work, true); } catch { }
            }
        }

        MediaStreams? probed = null;
        if (verb is "mp4" or "mov" or "mkv" or "webm" or "m4a" or "mp3" or "opus" or "flac" || (verb == "compress" && (FileKinds.IsVideo(file) || opts.LimitAudio && FileKinds.Of(file) == FileKind.Audio)))
            probed = await FfmpegProbe.ProbeAsync(ffmpegPath, file, ct);

        if (probed != null)
        {
            var remux = BuildRemuxArguments(action, file, output, probed);
            if (remux != null)
            {
                var (copied, _) = await RunFfmpegAsync(ffmpegPath, remux, report, ct, probed.DurationSeconds);
                if (copied && File.Exists(output) && new FileInfo(output).Length > 0) return (true, string.Empty);
                TryDelete(output);
            }
        }

        double expected = probed?.DurationSeconds ?? 0;
        if (verb == "speed" && meta.DurationSeconds > 0) expected = meta.DurationSeconds / SpeedOf(ParseAction(action).Preset);
        if (verb == "compress" && expected > 0 && meta.DurationSeconds <= 0) meta = meta with { DurationSeconds = expected };
        // Windows does not know the size of every kind of video.
        if (verb == "compress" && probed is { Width: > 0, Height: > 0 } && meta.Width <= 0) meta = meta with { Width = probed.Width, Height = probed.Height };
        var run = await EncodeAsync(ffmpegPath, Tune(BuildArguments(action, file, output, opts, meta, probed), opts), report, ct, expected);

        // "At most 10 MB" is a promise: when the encoder overshot, run again with exactly that much less.
        long limit = opts.TargetVideoSizeMb * 1024L * 1024L - opts.ReserveBytes;
        var tighter = opts.Clone();
        for (int again = 0; again < 2 && run.Ok && verb == "compress" && FileKinds.IsVideo(file) && PlanVideo(tighter, meta, probed).VideoKbps > 0
            && File.Exists(output) && new FileInfo(output).Length is var size && size > limit; again++)
        {
            AppLog.Info($"Result {size} is over the limit {limit}; encoding once more");
            tighter.BitrateScale = Math.Clamp(tighter.BitrateScale * limit / size * 0.97, 0.2, 1);
            run = await EncodeAsync(ffmpegPath, BuildArguments(action, file, output, tighter, meta, probed), report, ct, expected);
        }
        return run;
    }

    /// <summary>Adjusts finished arguments for a step inside a workflow; anything else stays as it is.</summary>
    internal static List<string> Tune(List<string> args, CompressionSettings opts)
    {
        void Set(string option, string value) { if (args.IndexOf(option) is >= 0 and var i && i + 1 < args.Count) args[i + 1] = value; }
        if (opts.Intermediate)
        {
            Set("-crf", "14");
            if (args.Contains("libx264")) Set("-preset", "veryfast");
            foreach (var quality in new[] { "-cq", "-global_quality", "-qp_i", "-qp_p", "-qp_b" }) Set(quality, "16");
        }
        if (opts.EncodeAudio && args.IndexOf("-c:a") is >= 0 and var a && args[a + 1] == "copy")
        {
            args[a + 1] = "aac";
            args.InsertRange(a + 2, ["-b:a", "192k"]);
        }
        return args;
    }

    private static async Task<ConversionResult> RunJoinAsync(List<string> files, string ffmpeg, CompressionSettings opts,
        IProgress<ConversionProgress>? progress, CancellationToken ct)
    {
        var clips = new List<(string Path, MediaStreams Streams)>();
        foreach (var f in files) clips.Add((f, await FfmpegProbe.ProbeAsync(ffmpeg, f, ct)));
        string firstExt = Path.GetExtension(files[0]).ToLowerInvariant();
        string ext = VideoContainersKept.Contains(firstExt) ? (firstExt == ".m4v" ? ".mp4" : firstExt) : ".mp4";
        string output = GetUniquePath(Path.Combine(Path.GetDirectoryName(files[0])!, $"Joined_{DateTime.Now:yyyyMMdd_HHmmss}{ext}"));
        string list = Path.Combine(Path.GetTempPath(), "Negarkhaneh", "concat_" + Guid.NewGuid().ToString("N")[..8] + ".txt");
        Directory.CreateDirectory(Path.GetDirectoryName(list)!);
        try
        {
            File.WriteAllText(list, BuildConcatList(files), new System.Text.UTF8Encoding(false));
            double total = clips.Sum(c => c.Streams.DurationSeconds);
            void Report(double f) => progress?.Report(new ConversionProgress(0, 1, Path.GetFileName(output), f));
            var (ok, error) = await RunFfmpegAsync(ffmpeg, BuildJoinArguments(clips, output, list, opts.HardwareEncoder), Report, ct, total);
            if (!ok && opts.HardwareEncoder != null)
            {
                TryDelete(output);
                (ok, error) = await RunFfmpegAsync(ffmpeg, BuildJoinArguments(clips, output, list, null), Report, ct, total);
            }
            if (!ok || !File.Exists(output))
            {
                TryDelete(output);
                return new ConversionResult(false, "چسباندن ویدیوها ناموفق بود: " + error, Array.Empty<string>(), null, files);
            }
            return new ConversionResult(true, $"{files.Count} ویدیو به هم چسبید: {Path.GetFileName(output)} ({FileKinds.FormatSize(new FileInfo(output).Length)})", new[] { output });
        }
        catch (OperationCanceledException)
        {
            TryDelete(output);
            throw;
        }
        finally
        {
            try { File.Delete(list); } catch { }
        }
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
        if (verb == "flow" && MediaWorkflows.Find(preset) is { } flow) return flow.Name;
        string label = ActionLabels.TryGetValue(verb, out var l) ? l : verb.ToUpperInvariant();
        if (preset != null && PresetLabels.TryGetValue(preset, out var p)) label += " — " + p;
        else if (preset != null && preset.StartsWith("u.", StringComparison.Ordinal) && FindCustomPreset(preset[2..]) is { } custom)
            label += " — " + custom.Name;
        return label;
    }

    private static readonly Regex DurationRegex = new(@"Duration:\s*(\d+):(\d+):(\d+(?:\.\d+)?)", RegexOptions.Compiled);

    internal static async Task<(bool Ok, string Error)> RunFfmpegAsync(
        string ffmpegPath, List<string> arguments, Action<double>? onFraction, CancellationToken ct, double expectedDuration = 0, string? workingDir = null)
    {
        var psi = new ProcessStartInfo
        {
            FileName = ffmpegPath,
            WorkingDirectory = workingDir ?? string.Empty,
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
