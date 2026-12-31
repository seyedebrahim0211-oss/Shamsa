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
        // A video dropped together with its .srt is still a video selection (the subtitle feeds "subtitles").
        var media = files.Where(f => !SubtitleTools.IsSubtitle(f)).ToList();
        if (media.Count > 0 && media.Count < files.Count && media.All(f => ClassifyOne(f) == DonutSelection.Video))
            return DonutSelection.Video;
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
    internal static readonly DonutItem Nearby = new("📡", "ارسال محلی", "phone", "انتقال مستقیم با LocalSend، نگارخانه یا کد QR در شبکهٔ محلی");
    private static readonly DonutItem Share = new("📤", "خروجی مجازی", "share", "ساخت فایل برای ایتا، تلگرام، واتس‌اپ و اینستاگرام بدون ارسال خودکار", "share");
    private static readonly DonutItem Restore = new("✨", "عکس هوشمند", "restore", "ترمیم، کیفیت، حذف پس‌زمینه و اشیا، جست‌وجو، عکس‌های مشابه و کپشن");
    private static readonly DonutItem Subtitle = new("💬", "زیرنویس", "subtitle", "چسباندن یا افزودن زیرنویس SRT/ASS (فارسی درست نمایش داده می‌شود)", "subtitle");
    private static readonly DonutItem Crop = new("⬚", "کادر", "crop", "برش کادر به ۹:۱۶، ۴:۵، ۱:۱ یا ۱۶:۹", "crop");
    private static readonly DonutItem Speed = new("⏩", "سرعت", "speed", "آهسته یا تند کردن (صدا هم‌زمان تنظیم می‌شود)", "speed");
    private static readonly DonutItem Watermark = new("©", "واترمارک", "watermark", "افزودن لوگو یا متن (از تنظیمات ابزارهای رسانه)");
    private static readonly DonutItem Cover = new("🎬", "کاور", "cover", "کاور ویدیو از فریم‌های خودش یا عکس دیگر (فقط یک فایل)");
    private static readonly DonutItem Flow = new("⚙", "دستور کار", "flow", "چند کار پشت سر هم با یک کلیک", "flow");
    private static readonly DonutItem Join = new("🔗", "چسباندن", "join", "چسباندن ویدیوها به ترتیب نام");
    private static readonly DonutItem Ocr = new("🔤", "متن", "ocr", "استخراج متن فارسی و انگلیسی (OCR ویندوز، بدون اینترنت)");
    private static readonly DonutItem PdfPages = new("📑", "صفحات", "pdfpages", "جدا کردن، چرخش، انتخاب صفحه‌ها و رمز", "pdfpages");

    // ------------------------------------------------------------------ faces

    public static DonutFace Primary(IReadOnlyList<string> files)
    {
        var s = Classify(files);
        var items = s switch
        {
            DonutSelection.Video => new[]
            {
                Convert, Compress, Trim, Share,
                new DonutItem("🎵", "صدا", "audio", "استخراج صدای ویدیو", "audio"),
                Subtitle,
                Nearby,
                new DonutItem("📸", "عکس فریم", "jpg", "ذخیرهٔ یک فریم شاخص به‌صورت JPG")
            },
            DonutSelection.Image => new[]
            {
                Convert, Compress,
                new DonutItem("📐", "اندازه", "resize", "تغییر ابعاد تصویر", "resize"),
                Share,
                new DonutItem("📄", "PDF", "pdf", "ساخت یک PDF از تصاویر (هر تصویر یک صفحه)"),
                Restore, Ocr, Nearby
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
                Speed, Zip
            },
            DonutSelection.Pdf => new[]
            {
                Compress,
                new DonutItem("🔗", "ادغام", "pdfmerge", "یکی کردن PDFها به ترتیب نام"),
                new DonutItem("🖼", "به عکس", "pdfimages", "ذخیرهٔ هر صفحه به‌صورت JPG"),
                Ocr, PdfPages, Zip, Shelf, CopyPath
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
                Flow, Join, Cover, Crop, Speed, Watermark,
                new DonutItem("🔇", "بی‌صدا", "mute", "حذف صدای ویدیو (بدون افت کیفیت)"),
                Zip, ZipEach
            },
            DonutSelection.Image => new[]
            {
                Flow, Crop, Watermark,
                new DonutItem("◐", "سیاه‌سفید", "gray", "تبدیل به سیاه و سفید"),
                new DonutItem("🛡", "حذف EXIF", "strip", "پاک کردن اطلاعات دوربین و مکان (GPS) پیش از اشتراک"),
                Zip, ZipEach
            },
            DonutSelection.Pdf => new[] { ZipEach, Shelf, CopyPath },
            DonutSelection.Audio => new[] { Flow, ZipEach, Shelf, CopyPath },
            DonutSelection.MixedMedia => new[] { Flow, ZipEach, Zip, Shelf, CopyPath },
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
                items = WithCustomPresets(CompressPresets(s), s, out _);
                break;

            case "compress-more":
                title = "پریست‌های من";
                WithCustomPresets(CompressPresets(s), s, out var overflow);
                items = overflow;
                break;

            case "share":
                title = "خروجی مجازی";
                items = new[]
                {
                    Preset("✈", "تلگرام", "compress:tg", "۷۲۰p با کیفیت خوب؛ عکس JPG تا ۱۲۸۰ پیکسل"),
                    Preset("🟠", "ایتا", "compress:eitaa", "زیر ۲۰ مگابایت با بهترین کیفیت ممکن در همین حجم؛ ویدیو، صدا و عکس"),
                    Preset("🎬", "ایتا + کاور", "cover", "انتخاب کاور و رساندن به زیر ۲۰ مگابایت در یک مرحله"),
                    Preset("🔪", "قسمت‌قسمت", "split", "ویدیوی بلند را به قسمت‌های زیر ۲۰ مگابایت با کیفیت خوب تقسیم می‌کند"),
                    Preset("💬", "واتس‌اپ", "compress:wa", "ویدیو زیر ۱۶ مگابایت (سقف ارسال واتس‌اپ)"),
                    Preset("📱", "استوری", "compress:igstory", "عمودی ۹:۱۶ (۱۰۸۰×۱۹۲۰) برای استوری و ریلز؛ کادر از وسط بریده می‌شود"),
                    Preset("🖼", "پست ۴:۵", "compress:igpost", "پست عمودی اینستاگرام (۱۰۸۰×۱۳۵۰)"),
                    Preset("⬛", "مربع", "compress:igsquare", "مربع ۱:۱ (۱۰۸۰×۱۰۸۰)")
                };
                break;

            case "subtitle":
                title = "زیرنویس";
                items = new[]
                {
                    Preset("🎙", "خودکار", "autosub", "گفتار فارسی فیلم را می‌نویسد تا اصلاح کنید و رویش بگذارید (بدون اینترنت)"),
                    Preset("💬", "روی تصویر", "subburn:std", "زیرنویس روی خود تصویر (برای اینستاگرام و تلگرام)"),
                    Preset("🔠", "درشت", "subburn:big", "روی تصویر با قلم درشت‌تر"),
                    Preset("⬛", "با کادر", "subburn:box", "روی تصویر با کادر نیمه‌شفاف تیره (خوانا روی هر صحنه)"),
                    Preset("⬆", "بالا", "subburn:top", "روی تصویر، بالای کادر"),
                    Preset("🎚", "جدا", "subsoft", "زیرنویس به‌صورت ترک جدا؛ پخش‌کننده می‌تواند خاموشش کند (بدون رمزگذاری دوباره)")
                };
                break;

            case "crop":
                title = "برش کادر";
                items = new[]
                {
                    Preset("📱", "۹:۱۶", "crop:916", "عمودی برای استوری، ریلز و شورتس"),
                    Preset("🖼", "۴:۵", "crop:45", "پست عمودی"),
                    Preset("⬛", "۱:۱", "crop:11", "مربع"),
                    Preset("🖥", "۱۶:۹", "crop:169", "افقی برای یوتیوب و نمایشگر")
                };
                if (s is DonutSelection.Video or DonutSelection.Image) items = [.. items, new DonutItem("⟳", "چرخش", "rotate", "چرخش ۹۰ درجه در جهت ساعت")];
                break;

            case "flow":
                title = "دستور کار";
                items = MediaWorkflows.Current().Select(w => new DonutItem(w.Icon, w.Name, w.Action, string.Join(" ← ", w.Summary())))
                    .Where(i => files.Count == 0 || ConverterService.IsApplicable(files, i.Action)).Take(MaxSlices - 1)
                    .Append(new DonutItem("✏", "ساخت / ویرایش", "flow", "ساختن و تغییر دادن دستور کارها")).ToArray();
                break;

            case "speed":
                title = "سرعت";
                items = new[]
                {
                    Preset("🐢", "۰٫۵×", "speed:0.5", "نصف سرعت (آهسته)"),
                    Preset("🚶", "۱٫۵×", "speed:1.5", "یک‌ونیم برابر"),
                    Preset("🐇", "۲×", "speed:2", "دو برابر سرعت")
                };
                break;

            case "pdfpages":
                title = "صفحات PDF";
                items = new[]
                {
                    Preset("✂", "جدا کردن", "pdfsplit", "هر صفحه یک PDF جدا"),
                    Preset("⟳", "چرخش", "pdfrotate", "چرخش همهٔ صفحه‌ها ۹۰ درجه"),
                    Preset("🔢", "انتخاب", "pdfextract", "انتخاب، حذف یا جابه‌جایی صفحه‌ها (مثلاً 3, 1-2, 9-7)"),
                    Preset("🔒", "رمزگذاری", "pdflock", "رمز برای باز کردن (AES-256)"),
                    Preset("🔓", "برداشتن رمز", "pdfunlock", "با رمز فعلی، نسخهٔ بدون رمز می‌سازد")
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

    /// <summary>Built-in compression presets for a selection (custom presets are added by WithCustomPresets).</summary>
    private static DonutItem[] CompressPresets(DonutSelection s)
    {
        return s switch
        {
            DonutSelection.Video => new[]
            {
                Preset("✨", "هوشمند", "compress:smart", "بر اساس تنظیمات کم‌حجم‌سازی شما"),
                Preset("🖥", "1080p", "compress:v1080", "حداکثر ۱۹۲۰ پیکسل، کیفیت خوب"),
                Preset("📱", "720p", "compress:v720", "حداکثر ۱۲۸۰ پیکسل، مناسب پیام‌رسان‌ها"),
                Preset("🪶", "480p", "compress:v480", "حداکثر ۸۵۴ پیکسل، بسیار سبک"),
                Preset("⚡", "H.265", "compress:hevc", "هم‌کیفیت با حجم تقریباً نصف (پخش روی دستگاه‌های جدید)"),
                Preset("🟠", "ایتا", "compress:eitaa", "زیر ۲۰ مگابایت با بهترین کیفیت ممکن در همین حجم"),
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
                Preset("🟠", "ایتا", "compress:eitaa", "MP3 زیر ۲۰ مگابایت؛ هرچه فایل کوتاه‌تر، کیفیت بالاتر"),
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
                Preset("🟠", "ایتا", "compress:eitaa", "هر ویدیو و صدا زیر ۲۰ مگابایت"),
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
    }

    /// <summary>
    /// Adds the user's presets for this kind of file after the built-in ones. When the ring would pass
    /// <see cref="MaxSlices"/>, the last slice becomes "more" and the rest go to the compress-more ring.
    /// </summary>
    private static DonutItem[] WithCustomPresets(DonutItem[] builtIn, DonutSelection s, out DonutItem[] overflow)
    {
        int kind = s switch
        {
            DonutSelection.Video => 1,
            DonutSelection.Image or DonutSelection.Gif => 2,
            DonutSelection.Audio => 3,
            DonutSelection.MixedMedia => 0,
            _ => -1
        };
        overflow = Array.Empty<DonutItem>();
        if (kind < 0) return builtIn;
        var custom = SettingsService.Current.CustomPresets
            .Where(p => p.Kind == 0 || p.Kind == kind)
            .Select(p => new DonutItem(string.IsNullOrWhiteSpace(p.Icon) ? "⭐" : p.Icon, p.Name, "compress:u." + p.Id, "پریست شما: " + p.Name))
            .ToArray();
        if (custom.Length == 0) return builtIn;
        var all = builtIn.Concat(custom).ToArray();
        if (all.Length <= MaxSlices) return all;
        // keep every custom preset reachable: the 8th slice opens the rest
        overflow = all.Skip(MaxSlices - 1).Where(i => i.Action.StartsWith("compress:u.", StringComparison.Ordinal)).ToArray();
        var head = all.Take(MaxSlices - 1).ToList();
        var moreFromBuiltIn = all.Skip(MaxSlices - 1).Where(i => !i.Action.StartsWith("compress:u.", StringComparison.Ordinal)).ToList();
        if (moreFromBuiltIn.Count > 0) overflow = moreFromBuiltIn.Concat(overflow).ToArray();
        head.Add(new DonutItem("➕", "بیشتر", "compress-more", "پریست‌های بیشتر", "compress-more"));
        return head.ToArray();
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
                "compress" or "compress-more" => true,
                "share" => files.Any(f => File.Exists(f) && FileKinds.FromExtension(Path.GetExtension(f)) is FileKind.Video or FileKind.Image),
                "subtitle" => ConverterService.IsApplicable(files, "subburn") || ConverterService.IsApplicable(files, "autosub"),
                "crop" => ConverterService.IsApplicable(files, "crop:916"),
                "flow" => ConverterService.IsApplicable(files, "flow"),
                "speed" => ConverterService.IsApplicable(files, "speed:2"),
                "pdfpages" => files.Any(f => File.Exists(f) && DocumentTools.IsPdf(f)),
                "convert" => files.Any(f => File.Exists(f) && FileKinds.FromExtension(Path.GetExtension(f)) is FileKind.Video or FileKind.Image or FileKind.Audio),
                "audio" => ConverterService.IsApplicable(files, "mp3"),
                "resize" => ConverterService.IsApplicable(files, "resize"),
                _ => false
            };
        }
        return item.Action switch
        {
            "phone" => files.Count > 0 && files.All(File.Exists),
            "restore" => files.Count > 0 && files.All(RePixel.Supports),
            "shelf" or "copypath" or "zip" => files.Count > 0,
            "zipeach" => files.Count > 1 || files.Any(Directory.Exists),
            _ => ConverterService.IsApplicable(files, item.Action)
        };
    }
}
