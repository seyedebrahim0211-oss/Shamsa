using System.Globalization;

namespace Shamsa.Services;

/// <summary>
/// Several tools saved under one name and run together. The order is fixed (frame, subtitle, speed, watermark, cover, size),
/// because only that order gives a good result: a subtitle must not be cropped, a cover must survive the compression.
/// </summary>
public sealed class MediaWorkflow
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "دستور کار من";
    public string Icon { get; set; } = "⚙";
    /// <summary>Preset of the crop action (916, 45, 11, 169) or empty.</summary>
    public string Crop { get; set; } = "";
    /// <summary>0 = none, 1 = written on the film, 2 = only an SRT file beside it.</summary>
    public int Subtitle { get; set; }
    public string SubtitleStyle { get; set; } = "std";
    /// <summary>0.5, 1.5, 2 or empty.</summary>
    public string Speed { get; set; } = "";
    public bool Watermark { get; set; }
    public bool Mute { get; set; }
    /// <summary>Sound files: silence at both ends removed, loudness levelled.</summary>
    public bool CleanSound { get; set; }
    /// <summary>Pictures: camera and place removed.</summary>
    public bool StripInfo { get; set; }
    /// <summary>0 = none, 1 = the liveliest frame, 2 = the frame at <see cref="CoverSecond"/>, 3 = <see cref="CoverImage"/>.</summary>
    public int Cover { get; set; }
    public double CoverSecond { get; set; } = 3;
    public string CoverImage { get; set; } = "";
    /// <summary>The cover is also the first moment of the film, which is what messengers show.</summary>
    public bool CoverFirstFrame { get; set; } = true;
    /// <summary>A compression preset, "split" or empty.</summary>
    public string Size { get; set; } = "";
    /// <summary>New files in this folder are processed on their own while <see cref="Watch"/> is on.</summary>
    public string WatchFolder { get; set; } = "";
    public bool Watch { get; set; }

    public MediaWorkflow Clone() => (MediaWorkflow)MemberwiseClone();
    public string Action => "flow:" + Id;

    /// <summary>What happens to this file, in order; empty when nothing here fits it.</summary>
    public List<string> StepsFor(string file)
    {
        var steps = new List<string>();
        void Add(bool wanted, string action) { if (wanted && ConverterService.IsSupported(file, action)) steps.Add(action); }
        var kind = FileKinds.FromExtension(Path.GetExtension(file));
        string compress = Size is "" or "split" ? "" : "compress:" + Size;
        switch (kind)
        {
            case FileKind.Video:
                if (Subtitle > 0) steps.Add("listen");
                Add(Crop != "", "crop:" + Crop);
                if (Cover > 0) steps.Add("picture");
                Add(Subtitle == 1, "subburn:" + SubtitleStyle);
                Add(Speed != "", "speed:" + Speed);
                Add(Watermark, "watermark");
                Add(Mute, "mute");
                if (Cover > 0 && CoverFirstFrame) steps.Add("frame");
                Add(compress != "", compress);
                Add(Size == "split", "split");
                Add(Cover > 0 && Size != "split", "cover");
                break;
            case FileKind.Image:
                Add(Crop != "", "crop:" + Crop);
                Add(Watermark, "watermark");
                Add(StripInfo, "strip");
                Add(compress != "", compress);
                break;
            case FileKind.Audio:
                Add(CleanSound, "silence");
                Add(CleanSound, "normalize");
                Add(Speed != "", "speed:" + Speed);
                Add(compress != "", compress);
                break;
        }
        return steps;
    }

    public bool AppliesTo(string file) => StepsFor(file).Count > 0;

    /// <summary>Short names of everything that is switched on, in the order it runs.</summary>
    public List<string> Summary()
    {
        var s = new List<string>();
        string Preset(string id) => ConverterService.PresetLabels.TryGetValue(id, out var l) ? l
            : id.StartsWith("u.", StringComparison.Ordinal) && ConverterService.FindCustomPreset(id[2..]) is { } p ? p.Name : id;
        if (Crop != "") s.Add("کادر " + Preset(Crop));
        if (Subtitle > 0) s.Add(Subtitle == 1 ? "زیرنویس روی فیلم" : "فایل زیرنویس");
        if (CleanSound) s.Add("تمیز کردن صدا");
        if (Speed != "") s.Add("سرعت " + Speed switch { "0.5" => "نصف", "1.5" => "۱٫۵ برابر", _ => "۲ برابر" });
        if (Watermark) s.Add("واترمارک");
        if (StripInfo) s.Add("حذف مکان عکس");
        if (Mute) s.Add("بی‌صدا");
        if (Cover > 0) s.Add("کاور");
        if (Size != "") s.Add(Size == "split" ? "قسمت‌های زیر ۲۰ مگابایت" : Preset(Size));
        return s;
    }

    public static string StepLabel(string step) => ConverterService.ParseAction(step).Verb switch
    {
        "listen" => "نوشتن گفتار",
        "crop" => "برش کادر",
        "picture" => "انتخاب کاور",
        "subburn" => "زیرنویس",
        "speed" => "سرعت",
        "watermark" => "واترمارک",
        "mute" => "حذف صدا",
        "frame" => "کاور در شروع فیلم",
        "cover" => "پیوست کاور",
        "compress" => "کم کردن حجم",
        "split" => "تقسیم",
        "strip" => "حذف اطلاعات عکس",
        "silence" => "حذف سکوت",
        "normalize" => "یکسان کردن صدا",
        _ => step
    };
}

/// <summary>The user's workflows.</summary>
public static class MediaWorkflows
{
    public const int Max = 20;
    /// <summary>Results of a watched folder are put here.</summary>
    public const string ReadyFolder = "آماده";
    public const string ReadySuffix = "_ready";

    private static readonly string[] Crops = ["", "916", "45", "11", "169"], Styles = ["std", "big", "box", "top"], Speeds = ["", "0.5", "1.5", "2"];
    public static readonly string[] Sizes = ["", "eitaa", "split", "wa", "tg", "smart", "v1080", "v720", "v480", "mb10", "mb25", "mb50"];

    public static List<MediaWorkflow> Defaults() =>
    [
        new() { Id = "eitaa001", Name = "آمادهٔ ایتا", Icon = "🟠", Cover = 1, Size = "eitaa" },
        new() { Id = "story001", Name = "استوری با زیرنویس", Icon = "📱", Crop = "916", Subtitle = 1, SubtitleStyle = "box", Size = "v1080" }
    ];

    /// <summary>Copies: changing them does nothing until <see cref="Save"/>.</summary>
    public static List<MediaWorkflow> Current() => SettingsService.Current.Workflows is { } list ? list.Select(w => w.Clone()).ToList() : Defaults();

    public static MediaWorkflow? Find(string? id) => id == null ? null : Current().FirstOrDefault(w => w.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

    public static void Save(IEnumerable<MediaWorkflow> flows) => SettingsService.Update(s => s.Workflows = Clean(flows));

    internal static List<MediaWorkflow> Clean(IEnumerable<MediaWorkflow> flows)
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return flows.Where(w => w != null).Take(Max).Select(w =>
        {
            var c = w.Clone();
            // The id is part of an action name, which is always lower case.
            c.Id = new string((c.Id ?? "").ToLowerInvariant().Where(char.IsAsciiLetterOrDigit).Take(16).ToArray());
            if (c.Id == "" || !used.Add(c.Id)) used.Add(c.Id = Guid.NewGuid().ToString("N")[..8]);
            c.Name = string.IsNullOrWhiteSpace(c.Name) ? "دستور کار" : c.Name.Trim();
            c.Icon = string.IsNullOrWhiteSpace(c.Icon) ? "⚙" : c.Icon.Trim();
            c.Crop = Crops.Contains(c.Crop) ? c.Crop : "";
            c.Speed = Speeds.Contains(c.Speed) ? c.Speed : "";
            c.SubtitleStyle = Styles.Contains(c.SubtitleStyle) ? c.SubtitleStyle : "std";
            c.Size = Sizes.Contains(c.Size) || c.Size?.StartsWith("u.", StringComparison.Ordinal) == true ? c.Size : "";
            c.Subtitle = Math.Clamp(c.Subtitle, 0, 2);
            c.Cover = Math.Clamp(c.Cover, 0, 3);
            c.CoverSecond = double.IsFinite(c.CoverSecond) ? Math.Max(0, c.CoverSecond) : 0;
            c.CoverImage ??= "";
            c.WatchFolder ??= "";
            return c;
        }).ToList();
    }

    /// <summary>Why this workflow cannot run yet, or null. Without files: the strict answer for the watched folder.</summary>
    public static string? Problem(MediaWorkflow w, IReadOnlyList<string>? files = null)
    {
        if (w.Summary().Count == 0) return "هنوز کاری برای این دستور کار انتخاب نشده است.";
        if (w.Watermark && !Views.MediaActions.IsWatermarkConfigured) return "متن یا لوگوی واترمارک هنوز تنظیم نشده است.";
        if (w.Size.StartsWith("u.", StringComparison.Ordinal) && ConverterService.FindCustomPreset(w.Size[2..]) == null) return "پریست حجمی که انتخاب شده بود حذف شده است؛ یکی دیگر انتخاب کنید.";
        if (w.Cover == 3 && !File.Exists(w.CoverImage)) return "عکس کاور پیدا نشد؛ دوباره انتخابش کنید.";
        if (NeedsSpeech(w))
        {
            var videos = files?.Where(f => File.Exists(f) && FileKinds.IsVideo(f)).ToList();
            if (files == null || files.Any(Directory.Exists) || videos!.Any(v => SubtitleTools.FindFor(v, files, videos!.Count) == null)) return "برای زیرنویس، بستهٔ گفتار فارسی باید نصب شود.";
        }
        return null;
    }

    /// <summary>The speech package is missing; films with a subtitle of their own can do without it.</summary>
    public static bool NeedsSpeech(MediaWorkflow w) => w.Subtitle > 0 && !AutoSubtitle.Installed;

    /// <summary>Why the watched folder does not work, or null.</summary>
    public static string? WatchProblem(MediaWorkflow w)
    {
        if (string.IsNullOrWhiteSpace(w.WatchFolder)) return "اول پوشه را انتخاب کنید.";
        if (!Directory.Exists(w.WatchFolder)) return "پوشه پیدا نشد؛ وقتی دوباره در دسترس باشد کار ادامه پیدا می‌کند.";
        var s = SettingsService.Current;
        if (s.AutoOrganizeEnabled && SameFolder(s.AutoOrganizeFolder, w.WatchFolder)) return "«مرتب‌سازی خودکار» روی همین پوشه روشن است و فایل‌ها را زودتر جابه‌جا می‌کند؛ پوشهٔ دیگری انتخاب کنید.";
        return Problem(w);
    }

    internal static bool SameFolder(string a, string b) =>
        a.Trim().TrimEnd('\\', '/').Equals(b.Trim().TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
}
