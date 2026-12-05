using System.Text;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace Shamsa.Services;

/// <summary>
/// Text from images and scanned PDFs with the OCR engine built into Windows 10/11 (offline, nothing uploaded).
/// Persian needs the Persian language (or just its OCR feature) installed in Windows.
/// </summary>
public static class OcrService
{
    public const string PersianMissingMessage =
        "موتور تشخیص متن فارسی ویندوز نصب نیست. در تنظیمات ویندوز › زمان و زبان › زبان، «فارسی» را اضافه کنید " +
        "(یا در PowerShell مدیر: Add-WindowsCapability -Online -Name \"Language.OCR~~~fa-IR~0.0.1.0\").";

    /// <summary>Persian engine when installed, otherwise the user's profile languages (English etc.).</summary>
    public static OcrEngine? CreateEngine(out bool persian)
    {
        persian = false;
        foreach (var tag in new[] { "fa-IR", "fa" })
        {
            try
            {
                var lang = new Language(tag);
                if (OcrEngine.IsLanguageSupported(lang) && OcrEngine.TryCreateFromLanguage(lang) is { } fa)
                {
                    persian = true;
                    return fa;
                }
            }
            catch { }
        }
        return OcrEngine.TryCreateFromUserProfileLanguages();
    }

    public static bool PersianAvailable
    {
        get
        {
            try { CreateEngine(out bool fa); return fa; }
            catch { return false; }
        }
    }

    /// <summary>Recognises an image or every page of a PDF and writes UTF-8 text (with BOM, so Notepad shows Persian) to <paramref name="output"/>.</summary>
    public static async Task<DocumentResult> ExtractToFileAsync(string input, string output, IProgress<double>? progress, CancellationToken ct)
    {
        try
        {
            var engine = CreateEngine(out bool persian);
            if (engine == null) return new DocumentResult(false, PersianMissingMessage);

            var text = new StringBuilder();
            if (DocumentTools.IsPdf(input))
            {
                var file = await Windows.Storage.StorageFile.GetFileFromPathAsync(input);
                var pdf = await Windows.Data.Pdf.PdfDocument.LoadFromFileAsync(file);
                for (uint i = 0; i < pdf.PageCount; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    using var page = pdf.GetPage(i);
                    using var ras = await DocumentTools.RenderPdfPageAsync(page, 220);
                    var decoder = await BitmapDecoder.CreateAsync(ras);
                    string pageText = await RecognizeAsync(engine, decoder);
                    if (pdf.PageCount > 1) text.AppendLine($"──── صفحهٔ {i + 1} ────");
                    text.AppendLine(pageText).AppendLine();
                    progress?.Report((i + 1.0) / pdf.PageCount);
                }
            }
            else
            {
                var file = await Windows.Storage.StorageFile.GetFileFromPathAsync(input);
                using var stream = await file.OpenReadAsync();
                var decoder = await BitmapDecoder.CreateAsync(stream);
                text.AppendLine(await RecognizeAsync(engine, decoder));
                progress?.Report(1);
            }

            string result = text.ToString().Trim();
            if (result.Length == 0)
                return new DocumentResult(false, persian ? "متنی در تصویر پیدا نشد." : "متنی پیدا نشد. " + PersianMissingMessage);
            await File.WriteAllTextAsync(output, result + Environment.NewLine, new UTF8Encoding(true), ct);
            return new DocumentResult(true, string.Empty, output);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            AppLog.Warn($"OCR failed for {input}: {ex.Message}");
            return new DocumentResult(false, "خواندن متن ممکن نشد: " + ex.Message);
        }
    }

    private static async Task<string> RecognizeAsync(OcrEngine engine, BitmapDecoder decoder)
    {
        uint max = OcrEngine.MaxImageDimension;
        uint w = decoder.OrientedPixelWidth, h = decoder.OrientedPixelHeight;
        var transform = new BitmapTransform();
        if (w > max || h > max)
        {
            double f = (double)max / Math.Max(w, h);
            transform.ScaledWidth = (uint)Math.Max(1, w * f);
            transform.ScaledHeight = (uint)Math.Max(1, h * f);
        }
        using var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
            transform, ExifOrientationMode.RespectExifOrientation, ColorManagementMode.DoNotColorManage);
        var result = await engine.RecognizeAsync(bitmap);
        return string.Join(Environment.NewLine, result.Lines.Select(l => l.Text));
    }
}
