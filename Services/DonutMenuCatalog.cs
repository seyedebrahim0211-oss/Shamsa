namespace Shamsa.Services;

/// <summary>One slice of the radial menu. <see cref="Submenu"/> opens another ring instead of running an action.</summary>
public sealed record DonutItem(string Icon, string Label, string Action, string Tooltip, string? Submenu = null)
{
    public bool IsSubmenu => Submenu != null;
}

/// <summary>A ring of slices with the text shown in the centre.</summary>
public sealed record DonutFace(string Title, IReadOnlyList<DonutItem> Items, string? SubmenuId = null);

/// <summary>What the selection is, used to pick the actions that make sense for it.</summary>
public enum DonutSelection { Empty, Video, Image, Gif, Audio, Pdf, Office, Generic, MixedMedia, Mixed }

/// <summary>
/// Decides which actions the radial menu offers for a selection: only what can really be done with
/// those files (no "MP4" for a photo, no "trim" for several files), with alternatives that fit them.
/// </summary>
public static class DonutMenuCatalog
{
    public const int MaxSlices = 8;

    public static DonutSelection Classify(IReadOnlyList<string> files)
    {
        if (files == null || files.Count == 0) return DonutSelection.Empty;
        var kinds = files.Select(ClassifyOne).Distinct().ToList();
        if (kinds.Count == 1) return kinds[0];
        if (kinds.All(k => k is DonutSelection.Image or DonutSelection.Gif)) return DonutSelection.Image;
        if (kinds.All(k => k is DonutSelection.Video or DonutSelection.Image or DonutSelection.Gif or DonutSelection.Audio)) return DonutSelection.MixedMedia;
        return DonutSelection.Mixed;
    }

    private static DonutSelection ClassifyOne(string path)
    {
        if (Directory.Exists(path)) return DonutSelection.Generic;
        string ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext == ".gif") return DonutSelection.Gif;
        if (DocumentTools.IsPdf(path)) return DonutSelection.Pdf;
        if (DocumentTools.IsOffice(path)) return DonutSelection.Office;
        return FileKinds.FromExtension(ext) switch
        {
            FileKind.Video => DonutSelection.Video,
            FileKind.Image => DonutSelection.Image,
            FileKind.Audio => DonutSelection.Audio,
            _ => DonutSelection.Generic
        };
    }

    public static string TitleFor(DonutSelection s) => s switch
    {
        DonutSelection.Video => "ویدیو",
        DonutSelection.Image => "تصویر",
        DonutSelection.Gif => "گیف",
        DonutSelection.Audio => "صوت",
        DonutSelection.Pdf => "PDF",
        DonutSelection.Office => "سند آفیس",
        DonutSelection.MixedMedia => "رسانه",
        DonutSelection.Empty => "فایل را رها کنید",
        _ => "فایل"
    };

    // ------------------------------------------------------------------ shared slices

    private static readonly DonutItem Compress = new("🗜", "کم‌حجم", "compress", "کم‌حجم‌سازی — انتخاب کیفیت، فرمت یا سقف حجم", "compress");
    private static readonly DonutItem Convert = new("🔄", "تبدیل", "convert", "تبدیل به فرمت دیگر", "convert");
    private static readonly DonutItem Zip = new("📦", "ZIP", "zip", "فشرده‌سازی همه در یک فایل ZIP");
    private static readonly DonutItem ZipEach = new("🗂", "ZIP جدا", "zipeach", "یک ZIP جداگانه برای هر مورد");
    private static readonly DonutItem Shelf = new("🧺", "قفسه", "shelf", "نگه‌داشتن در قفسهٔ موقت برای کشیدن بعدی");
    private static readonly DonutItem CopyPath = new("📋", "کپی مسیر", "copypath", "کپی مسیر کامل در کلیپ‌بورد");
    private static readonly DonutItem Trim = new("✂", "برش", "trim", "برش دقیق با پیش‌نمایش (فقط یک فایل)");

    // ------------------------------------------------------------------ faces

    public static DonutFace Primary(IReadOnlyList<string> files)
    {
        var s = Classify(files);
        var items = s switch
        {
            DonutSelection.Video => new[]
            {
                Convert, Compress, Trim,
                new DonutItem("🎵", "صدا", "audio", "استخراج صدای ویدیو", "audio"),
                new DonutItem("🎞", "GIF", "gif", "ساخت GIF متحرک"),
                new DonutItem("📸", "عکس فریم", "jpg", "ذخیرهٔ یک فریم شاخص به‌صورت JPG")
            },
            DonutSelection.Image => new[]
            {
                Convert, Compress,
                new DonutItem("📐", "اندازه", "resize", "تغییر ابعاد تصویر", "resize"),
                new DonutItem("📄", "PDF", "pdf", "ساخت یک PDF از تصاویر (هر تصویر یک صفحه)"),
                new DonutItem("⟳", "چرخش", "rotate", "چرخش ۹۰ درجه در جهت ساعت"),
                Zip
            },
            DonutSelection.Gif => new[]
            {
                Convert, Compress,
                new DonutItem("📄", "PDF", "pdf", "ساخت PDF از تصاویر"),
                Zip, Shelf, CopyPath
            },
            DonutSelection.Audio => new[]
            {
                Convert, Compress, Trim,
                new DonutItem("🔊", "بلندی صدا", "normalize", "یکسان‌سازی بلندی صدا (استاندارد پخش)"),
                new DonutItem("⏭", "حذف سکوت", "silence", "حذف سکوت ابتدا و انتهای فایل"),
                Zip
            },
            DonutSelection.Pdf => new[]
            {
                Compress,
                new DonutItem("🔗", "ادغام", "pdfmerge", "یکی کردن PDFها به ترتیب نام"),
                new DonutItem("🖼", "به عکس", "pdfimages", "ذخیرهٔ هر صفحه به‌صورت JPG"),
                Zip, Shelf, CopyPath
            },
            DonutSelection.Office => new[] { Compress, Zip, Shelf, CopyPath },
            DonutSelection.MixedMedia => new[]
            {
                Compress,
                new DonutItem("🎵", "MP3", "mp3", "استخراج یا تبدیل صدا به MP3"),
                new DonutItem("📄", "PDF", "pdf", "PDF از تصاویر انتخاب‌شده"),
                Zip, Shelf, CopyPath
            },
            DonutSelection.Empty => new[] { Compress, Convert, Zip, Shelf, CopyPath },
            _ => new[] { Compress, Zip, Shelf, CopyPath }
        };
        return new DonutFace(TitleFor(s), Filter(items, files));
    }

    /// <summary>Second ring (Tab / wheel / centre click): extra tools that do not fit the first one.</summary>
    public static DonutFace Tools(IReadOnlyList<string> files)
    {
        var s = Classify(files);
        IEnumerable<DonutItem> items = s switch
        {
            DonutSelection.Video => new[]
            {
                new DonutItem("🔇", "بی‌صدا", "mute", "حذف صدای ویدیو (بدون افت کیفیت)"),
                new DonutItem("⟳", "چرخش", "rotate", "چرخش ۹۰ درجه در جهت ساعت"),
                Zip, Shelf, CopyPath
            },
            DonutSelection.Image => new[]
            {
                new DonutItem("◐", "سیاه‌سفید", "gray", "تبدیل به سیاه و سفید"),
                new DonutItem("🛡", "حذف EXIF", "strip", "پاک کردن اطلاعات دوربین و مکان (GPS) پیش از اشتراک"),
                ZipEach, Shelf, CopyPath
            },
            DonutSelection.Audio => new[] { ZipEach, Shelf, CopyPath },
            _ => new[] { ZipEach, Zip, Shelf, CopyPath }
        };
        var primary = Primary(files).Items.Select(i => i.Action).ToHashSet();
        var list = Filter(items.Where(i => !primary.Contains(i.Action)), files);
        return new DonutFace("ابزار بیشتر", list);
    }

    public static DonutFace? Submenu(string id, IReadOnlyList<string> files)
    {
        var s = Classify(files);
        DonutItem[] items;
        string title;
        switch (id)
        {
            case "compress":
                title = "کم‌حجم‌سازی";
                items = s switch
                {
                    DonutSelection.Video => new[]
                    {
                        Preset("✨", "هوشمند", "compress:smart", "بر اساس تنظیمات کم‌حجم‌سازی شما"),
                        Preset("🖥", "1080p", "compress:v1080", "حداکثر ۱۹۲۰ پیکسل، کیفیت خوب"),
                        Preset("📱", "720p", "compress:v720", "حداکثر ۱۲۸۰ پیکسل، مناسب پیام‌رسان‌ها"),
                        Preset("🪶", "480p", "compress:v480", "حداکثر ۸۵۴ پیکسل، بسیار سبک"),
                        Preset("⚡", "H.265", "compress:hevc", "هم‌کیفیت با حجم تقریباً نصف (پخش روی دستگاه‌های جدید)"),
                        Preset("🎯", "≤ ۲۵MB", "compress:mb25", "حجم نهایی حداکثر ۲۵ مگابایت"),
                        Preset("🎯", "≤ ۱۰MB", "compress:mb10", "حجم نهایی حداکثر ۱۰ مگابایت")
                    },
                    DonutSelection.Image or DonutSelection.Gif => new[]
                    {
                        Preset("✨", "هوشمند", "compress:smart", "بر اساس تنظیمات کم‌حجم‌سازی شما"),
                        Preset("🌐", "WEBP", "compress:webp", "کم‌حجم‌ترین فرمت برای وب و پیام‌رسان"),
                        Preset("📷", "JPG", "compress:jpg", "سازگار با همه‌جا"),
                        Preset("📎", "حفظ فرمت", "compress:keep", "همان فرمت اصلی با حجم کمتر"),
                        Preset("🖥", "۱۹۲۰px", "compress:px1920", "حداکثر ۱۹۲۰ پیکسل"),
                        Preset("½", "نصف ابعاد", "compress:half", "نصف طول و عرض"),
                        Preset("🪶", "حداکثر", "compress:max", "کمترین حجم ممکن (WEBP، ۱۲۸۰px)")
                    },
                    DonutSelection.Audio => new[]
                    {
                        Preset("✨", "هوشمند", "compress:smart", "بر اساس تنظیمات کم‌حجم‌سازی شما"),
                        Preset("🎵", "MP3 128", "compress:a128", "کیفیت خوب موسیقی"),
                        Preset("🎙", "MP3 64", "compress:a64", "مناسب گفتار و پادکست"),
                        Preset("🍏", "M4A 96", "compress:aac96", "AAC، هم‌کیفیت با حجم کمتر"),
                        Preset("🪶", "OPUS 48", "compress:opus48", "کمترین حجم با کیفیت قابل قبول")
                    },
                    DonutSelection.Pdf or DonutSelection.Office => new[]
                    {
                        Preset("🖨", "کیفیت چاپ", "compress:print", "تصاویر داخل فایل تا ۲۴۰۰ پیکسل"),
                        Preset("⚖", "متعادل", "compress:balanced", "پیشنهادی: تصاویر تا ۱۶۰۰ پیکسل"),
                        Preset("🪶", "حداکثر", "compress:max", "کمترین حجم برای ارسال (تصاویر تا ۱۱۰۰ پیکسل)")
                    },
                    DonutSelection.MixedMedia => new[]
                    {
                        Preset("✨", "هوشمند", "compress:smart", "هر فایل به روش مناسب خودش"),
                        Preset("💎", "کیفیت بالا", "compress:high", "کاهش ملایم حجم"),
                        Preset("⚖", "متعادل", "compress:balanced", "پیشنهادی"),
                        Preset("🪶", "حداکثر", "compress:max", "کمترین حجم")
                    },
                    _ => new[]
                    {
                        Preset("📦", "ZIP یکجا", "zip", "همه در یک فایل ZIP با بیشترین فشرده‌سازی"),
                        Preset("🗂", "ZIP جدا", "zipeach", "یک ZIP برای هر مورد"),
                        Preset("🗜", "هر فایل", "compress:balanced", "کم‌حجم‌سازی هر فایل به روش مناسب خودش (و رسانه‌ها و اسناد داخل پوشه‌ها)")
                    }
                };
                break;

            case "convert":
                title = "تبدیل به";
                items = s switch
                {
                    DonutSelection.Video => new[]
                    {
                        Format("🎬", "MP4", "mp4", "سازگار با همه دستگاه‌ها (اگر ممکن باشد بدون افت و فوری)"),
                        Format("🎞", "MKV", "mkv", "بدون افت کیفیت، همراه زیرنویس‌ها"),
                        Format("🌐", "WEBM", "webm", "ویدیو برای وب (VP9)"),
                        Format("🍏", "MOV", "mov", "مناسب اپل و نرم‌افزارهای تدوین"),
                        Format("🎞", "GIF", "gif", "انیمیشن GIF"),
                        Format("✨", "WEBP", "webp", "انیمیشن WEBP، کم‌حجم‌تر از GIF")
                    },
                    DonutSelection.Gif => new[]
                    {
                        Format("🎬", "MP4", "mp4", "ویدیوی MP4 (حجم بسیار کمتر از GIF)"),
                        Format("🌐", "WEBM", "webm", "ویدیو برای وب"),
                        Format("✨", "WEBP", "webp", "انیمیشن WEBP"),
                        Format("🖼", "PNG", "png", "فریم اول به PNG"),
                        Format("📷", "JPG", "jpg", "فریم اول به JPG")
                    },
                    DonutSelection.Image => new[]
                    {
                        Format("🖼", "PNG", "png", "بدون افت، با پشتیبانی شفافیت"),
                        Format("📷", "JPG", "jpg", "سازگار با همه‌جا (پس‌زمینهٔ شفاف سفید می‌شود)"),
                        Format("🌐", "WEBP", "webp", "کم‌حجم برای وب"),
                        Format("🚀", "AVIF", "avif", "نسل جدید، کمترین حجم"),
                        Format("🪟", "ICO", "ico", "آیکون ویندوز (حداکثر ۲۵۶ پیکسل)"),
                        Format("🧱", "BMP", "bmp", "بیت‌مپ بدون فشرده‌سازی")
                    },
                    DonutSelection.Audio => new[]
                    {
                        Format("🎵", "MP3", "mp3", "سازگار با همه‌جا"),
                        Format("🍏", "M4A", "m4a", "AAC، کیفیت بهتر در حجم برابر"),
                        Format("🎚", "WAV", "wav", "بدون فشرده‌سازی، برای تدوین"),
                        Format("💿", "FLAC", "flac", "بدون افت با حجم کمتر از WAV"),
                        Format("🪶", "OPUS", "opus", "بسیار کم‌حجم برای گفتار و پیام")
                    },
                    _ => Array.Empty<DonutItem>()
                };
                items = DropSameFormat(items, files);
                break;

            case "audio":
                title = "استخراج صدا";
                items = new[]
                {
                    Format("🎵", "MP3", "mp3", "سازگار با همه‌جا"),
                    Format("🍏", "M4A", "m4a", "اگر صدای ویدیو AAC باشد، بدون افت و فوری"),
                    Format("🎚", "WAV", "wav", "بدون فشرده‌سازی"),
                    Format("💿", "FLAC", "flac", "بدون افت")
                };
                break;

            case "resize":
                title = "تغییر اندازه";
                items = new[]
                {
                    Preset("🖥", "۱۹۲۰px", "resize:px1920", "ضلع بزرگ‌تر حداکثر ۱۹۲۰ پیکسل"),
                    Preset("💻", "۱۲۸۰px", "resize:px1280", "ضلع بزرگ‌تر حداکثر ۱۲۸۰ پیکسل"),
                    Preset("📱", "۱۰۲۴px", "resize:px1024", "ضلع بزرگ‌تر حداکثر ۱۰۲۴ پیکسل"),
                    Preset("🔹", "۵۱۲px", "resize:px512", "ضلع بزرگ‌تر حداکثر ۵۱۲ پیکسل"),
                    Preset("½", "نصف", "resize:half", "نصف طول و عرض")
                };
                break;

            default:
                return null;
        }

        var list = Filter(items, files);
        return list.Count == 0 ? null : new DonutFace(title, list, id);
    }

    private static DonutItem Preset(string icon, string label, string action, string tip) => new(icon, label, action, tip);
    private static DonutItem Format(string icon, string label, string action, string tip) => new(icon, label, action, tip);

    /// <summary>Converting MP4 to MP4 is pointless: hide the format every selected file already has.</summary>
    private static DonutItem[] DropSameFormat(DonutItem[] items, IReadOnlyList<string> files)
    {
        var exts = files.Where(File.Exists).Select(f => Path.GetExtension(f).TrimStart('.').ToLowerInvariant()
            .Replace("jpeg", "jpg").Replace("jfif", "jpg")).Distinct().ToList();
        if (exts.Count != 1) return items;
        return items.Where(i => i.Action != exts[0]).ToArray();
    }

    /// <summary>Keeps only slices that apply to the selection (an empty selection keeps everything).</summary>
    private static List<DonutItem> Filter(IEnumerable<DonutItem> items, IReadOnlyList<string> files)
    {
        var result = new List<DonutItem>();
        foreach (var item in items)
        {
            if (result.Count >= MaxSlices) break;
            if (files.Count == 0 || IsAvailable(item, files)) result.Add(item);
        }
        return result;
    }

    public static bool IsAvailable(DonutItem item, IReadOnlyList<string> files)
    {
        if (item.IsSubmenu)
        {
            return item.Submenu switch
            {
                "compress" => true,
                "convert" => files.Any(f => File.Exists(f) && FileKinds.FromExtension(Path.GetExtension(f)) is FileKind.Video or FileKind.Image or FileKind.Audio),
                "audio" => ConverterService.IsApplicable(files, "mp3"),
                "resize" => ConverterService.IsApplicable(files, "resize"),
                _ => false
            };
        }
        return item.Action switch
        {
            "shelf" or "copypath" or "zip" => files.Count > 0,
            "zipeach" => files.Count > 1 || files.Any(Directory.Exists),
            _ => ConverterService.IsApplicable(files, item.Action)
        };
    }
}
