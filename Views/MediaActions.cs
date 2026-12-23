using Shamsa.Services;

namespace Shamsa.Views;

/// <summary>
/// One entry point for starting a media action from the radial menu, Explorer's menu or the command line:
/// asks for what the action needs (password, page list, FFmpeg, watermark settings) and queues it.
/// </summary>
internal static class MediaActions
{
    public static bool IsWatermarkConfigured =>
        !string.IsNullOrWhiteSpace(SettingsService.Current.WatermarkText) || File.Exists(SettingsService.Current.WatermarkImagePath);

    /// <summary>True when starting this action will open a dialog first (the radial menu hides itself before that).</summary>
    public static bool NeedsPrompt(string action, IReadOnlyList<string> files)
    {
        var (verb, preset) = ConverterService.ParseAction(action);
        if (verb == "flow" && (MediaWorkflows.Find(preset) is not { } flow || MediaWorkflows.Problem(flow, files) != null)) return true;
        return verb is "pdflock" or "pdfunlock" or "pdfextract" or "trim" or "cover" or "autosub"
               || (verb == "watermark" && !IsWatermarkConfigured)
               || (ConverterService.ActionNeedsFfmpeg(files, action) && !FfmpegManager.IsAvailable());
    }

    /// <summary>Starts the action. Returns the queued job, or null when nothing was queued (cancelled, opened a window, not applicable).</summary>
    public static MediaJob? Start(string action, IReadOnlyList<string> files)
    {
        var (verb, preset) = ConverterService.ParseAction(action);
        string label = ConverterService.ActionLabel(action);

        if (verb == "flow")
        {
            if (preset == null) { WorkflowPage.Open(files); return null; }
            if (MediaWorkflows.Find(preset) is not { } flow) { Notifier.Show("این دستور کار پیدا نشد؛ شاید حذف شده باشد."); return null; }
            if (MediaWorkflows.Problem(flow, files) is { } problem)
            {
                Notifier.Show($"«{flow.Name}»: {problem}");
                WorkflowPage.Open(files, flow.Id);
                return null;
            }
        }

        if (verb == "cover")
        {
            if (files.FirstOrDefault(f => File.Exists(f) && ConverterService.IsSupported(f, "cover")) is not { } video) { Notifier.Show("برای کاور، یک فایل ویدیو انتخاب کنید."); return null; }
            if (FfmpegSetupWindow.EnsureAvailable("برای گذاشتن کاور روی ویدیو موتور FFmpeg لازم است.")) VideoCoverWindow.Open(video);
            return null;
        }

        if (verb == "autosub")
        {
            if (files.FirstOrDefault(f => File.Exists(f) && ConverterService.IsSupported(f, "autosub")) is not { } film) { Notifier.Show("برای زیرنویس، یک فایل ویدیو انتخاب کنید."); return null; }
            if (FfmpegSetupWindow.EnsureAvailable("برای زیرنویس خودکار موتور FFmpeg لازم است.")) AutoSubtitleWindow.Open(film);
            return null;
        }

        if (verb == "trim")
        {
            if (!FfmpegSetupWindow.EnsureAvailable("برای برش ویدیو و صدا موتور FFmpeg لازم است.")) return null;
            var file = files.FirstOrDefault(File.Exists);
            if (file != null) MediaTrimWindow.Open(file);
            return null;
        }

        if (!ConverterService.IsApplicable(files, action))
        {
            Notifier.Show(verb is "subburn" or "subsoft"
                ? "زیرنویسی پیدا نشد. فایل SRT را همراه ویدیو بکشید یا با همان نام کنار ویدیو بگذارید."
                : $"«{label}» برای این فایل‌ها کاربرد ندارد.");
            return null;
        }

        if (verb == "watermark" && !IsWatermarkConfigured)
        {
            Notifier.Show("اول متن یا لوگوی واترمارک را تنظیم کنید.");
            MediaToolsSettingsWindow.ShowSettings(MediaToolsSettingsWindow.TabWatermark);
            return null;
        }

        string? secret = null;
        switch (verb)
        {
            case "pdflock":
                while (true)
                {
                    secret = InputDialog.Ask("رمزگذاری PDF", "رمزی که برای باز کردن فایل لازم است (رمزگذاری AES-256، با حروف و اعداد انگلیسی). رمز را جایی یادداشت کنید؛ بدون آن فایل باز نمی‌شود.",
                        password: true, confirm: true);
                    if (secret == null) return null;
                    secret = DocumentTools.NormalizePassword(secret);
                    if (DocumentTools.IsAsciiPassword(secret)) break;
                    Notifier.Show(DocumentTools.NonAsciiPasswordMessage);
                }
                break;
            case "pdfunlock":
                secret = InputDialog.Ask("برداشتن رمز PDF", "رمز فعلی فایل:", password: true);
                if (secret == null) return null;
                break;
            case "pdfextract":
            {
                var pdf = files.First(f => File.Exists(f) && DocumentTools.IsPdf(f));
                int pages = CountPages(pdf);
                string hint = pages > 0 ? $"این PDF {DocumentPreviewService.PersianNumber(pages)} صفحه دارد. " : string.Empty;
                secret = InputDialog.Ask("انتخاب و ترتیب صفحات",
                    hint + "صفحه‌ها را به ترتیب دلخواه بنویسید؛ مثلاً «1-3, 7» برای جدا کردن، «3, 1, 2» برای جابه‌جایی، «10-1» برای وارونه کردن.",
                    pages > 0 ? $"1-{pages}" : "1");
                if (secret == null) return null;
                break;
            }
        }

        if (ConverterService.ActionNeedsFfmpeg(files, action) && !FfmpegManager.IsAvailable()
            && !FfmpegSetupWindow.EnsureAvailable($"برای «{label}» موتور FFmpeg لازم است."))
            return null;

        return JobQueue.Enqueue(action, files, secret);
    }

    private static int CountPages(string pdf)
    {
        try
        {
            using var doc = PdfSharp.Pdf.IO.PdfReader.Open(pdf, PdfSharp.Pdf.IO.PdfDocumentOpenMode.Import);
            return doc.PageCount;
        }
        catch { return 0; }
    }

    /// <summary>Actions the command line / Explorer menu may start (no arbitrary verbs).</summary>
    public static bool IsKnownAction(string action)
    {
        var (verb, _) = ConverterService.ParseAction(action);
        return verb.Length > 0 && (ConverterService.ActionLabels.ContainsKey(verb) || verb == "compress");
    }
}
