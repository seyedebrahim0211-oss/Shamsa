using System.IO.Compression;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;
using PdfSharp.Pdf.IO;

namespace Shamsa.Services;

/// <summary>Outcome of one document operation.</summary>
public readonly record struct DocumentResult(bool Success, string Error, string? Output = null);

/// <summary>
/// Document tools without FFmpeg: PDF and Office compression (embedded pictures are downscaled and
/// re-encoded, streams recompressed), merging PDFs, images → PDF and PDF pages → images.
/// </summary>
public static class DocumentTools
{
    public static readonly HashSet<string> OfficeExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".docx", ".xlsx", ".pptx", ".docm", ".xlsm", ".pptm", ".odt", ".ods", ".odp"
    };

    public static bool IsPdf(string path) => Path.GetExtension(path).Equals(".pdf", StringComparison.OrdinalIgnoreCase);
    public static bool IsOffice(string path) => OfficeExtensions.Contains(Path.GetExtension(path));

    /// <summary>(longest side in px, JPEG quality) per level: 0=print, 1=balanced, 2=maximum.</summary>
    public static (int MaxSide, int Quality) LevelParams(int level) => Math.Clamp(level, 0, 2) switch
    {
        0 => (2400, 82),
        1 => (1600, 68),
        _ => (1100, 52)
    };

    // ------------------------------------------------------------------ PDF compression

    public static DocumentResult CompressPdf(string input, string output, int level, CancellationToken ct = default)
    {
        var (maxSide, quality) = LevelParams(level);
        try
        {
            using var doc = PdfReader.Open(input, PdfDocumentOpenMode.Modify);
            var visited = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
            foreach (var page in doc.Pages)
            {
                ct.ThrowIfCancellationRequested();
                ProcessResources(page.Elements.GetDictionary("/Resources"), visited, maxSide, quality, level, depth: 0, ct);
            }

            doc.Options.NoCompression = false;
            doc.Options.CompressContentStreams = true;
            doc.Options.FlateEncodeMode = PdfFlateEncodeMode.BestCompression;
            doc.Options.UseFlateDecoderForJpegImages = PdfUseFlateDecoderForJpegImages.Never;
            doc.Save(output);
            return new DocumentResult(true, string.Empty, output);
        }
        catch (OperationCanceledException) { throw; }
        catch (PdfReaderException ex)
        {
            return new DocumentResult(false, ex.Message.Contains("password", StringComparison.OrdinalIgnoreCase)
                ? "PDF رمزدار است" : "ساختار PDF خوانده نشد");
        }
        catch (Exception ex)
        {
            AppLog.Warn($"PDF compression failed for {input}: {ex}");
            return new DocumentResult(false, ex.Message);
        }
    }

    private static void ProcessResources(PdfDictionary? resources, HashSet<PdfDictionary> visited,
        int maxSide, int quality, int level, int depth, CancellationToken ct)
    {
        if (resources == null || depth > 6) return;
        var xobjects = resources.Elements.GetDictionary("/XObject");
        if (xobjects == null) return;

        foreach (var key in xobjects.Elements.Keys.ToList())
        {
            ct.ThrowIfCancellationRequested();
            var item = xobjects.Elements[key];
            var dict = (item as PdfReference)?.Value as PdfDictionary ?? item as PdfDictionary;
            if (dict == null || !visited.Add(dict)) continue;

            string subtype = dict.Elements.GetName("/Subtype");
            if (subtype == "/Form")
                ProcessResources(dict.Elements.GetDictionary("/Resources"), visited, maxSide, quality, level, depth + 1, ct);
            else if (subtype == "/Image")
            {
                try { RecompressImage(dict, maxSide, quality, level); }
                catch (Exception ex) { AppLog.Warn("PDF image skipped: " + ex.Message); }
            }
        }
    }

    private static void RecompressImage(PdfDictionary image, int maxSide, int quality, int level)
    {
        if (image.Stream?.Value is not { Length: > 0 } raw) return;
        if (image.Elements.GetBoolean("/ImageMask") || image.Elements.ContainsKey("/Decode")) return;
        if (image.Elements["/Mask"] is PdfArray) return;
        if (image.Elements.GetInteger("/BitsPerComponent") is int bpc && bpc != 8 && bpc != 0) return;

        int channels = ColorChannels(image.Elements["/ColorSpace"]);
        if (channels is not (1 or 3)) return; // CMYK, Lab, indexed palettes… are left untouched

        string filter = FilterName(image.Elements["/Filter"]);
        BitmapSource? source;
        if (filter == "/DCTDecode")
        {
            source = DecodeBitmap(raw);
        }
        else if (filter == "/FlateDecode" && level >= 2)
        {
            int w = image.Elements.GetInteger("/Width"), h = image.Elements.GetInteger("/Height");
            if (w * (long)h < 200_000) return;
            byte[] pixels = image.Stream.UnfilteredValue;
            if (pixels.Length < w * (long)h * channels) return;
            var fmt = channels == 3 ? PixelFormats.Rgb24 : PixelFormats.Gray8;
            source = BitmapSource.Create(w, h, 96, 96, fmt, null, pixels, w * channels);
        }
        else return;

        if (source == null) return;
        int outW = source.PixelWidth, outH = source.PixelHeight;
        int longSide = Math.Max(outW, outH);
        if (longSide > maxSide)
        {
            double f = (double)maxSide / longSide;
            source = new TransformedBitmap(source, new ScaleTransform(f, f));
            outW = source.PixelWidth;
            outH = source.PixelHeight;
        }
        if (source.Format != PixelFormats.Gray8 && source.Format != PixelFormats.Rgb24 && source.Format != PixelFormats.Bgr24 && source.Format != PixelFormats.Bgr32)
            source = new FormatConvertedBitmap(source, channels == 1 ? PixelFormats.Gray8 : PixelFormats.Bgr24, null, 0);

        byte[] jpeg = EncodeJpeg(source, quality);
        if (jpeg.Length >= raw.Length * 0.92) return; // not worth it

        image.Stream.Value = jpeg;
        image.Elements.SetName("/Filter", "/DCTDecode");
        image.Elements.Remove("/DecodeParms");
        image.Elements.SetInteger("/Width", outW);
        image.Elements.SetInteger("/Height", outH);
        image.Elements.SetInteger("/BitsPerComponent", 8);
        image.Elements.SetName("/ColorSpace", source.Format == PixelFormats.Gray8 ? "/DeviceGray" : "/DeviceRGB");
        image.Elements.SetInteger("/Length", jpeg.Length);
    }

    private static string FilterName(PdfItem? item) => item switch
    {
        PdfName n => n.Value,
        PdfArray { Elements.Count: 1 } a when a.Elements[0] is PdfName n1 => n1.Value,
        _ => string.Empty
    };

    private static int ColorChannels(PdfItem? cs)
    {
        if (cs is PdfReference r) cs = r.Value;
        switch (cs)
        {
            case PdfName n:
                return n.Value switch { "/DeviceRGB" or "/CalRGB" => 3, "/DeviceGray" or "/CalGray" => 1, _ => 0 };
            case PdfArray a when a.Elements.Count >= 2 && a.Elements[0] is PdfName kind:
                if (kind.Value == "/ICCBased")
                {
                    var icc = (a.Elements[1] as PdfReference)?.Value as PdfDictionary;
                    return icc?.Elements.GetInteger("/N") is int n2 and (1 or 3) ? n2 : 0;
                }
                return kind.Value is "/CalRGB" ? 3 : kind.Value is "/CalGray" ? 1 : 0;
            default:
                return 0;
        }
    }

    // ------------------------------------------------------------------ Office (zip packages)

    public static DocumentResult CompressOffice(string input, string output, int level, CancellationToken ct = default)
    {
        var (maxSide, quality) = LevelParams(level);
        try
        {
            using (var src = ZipFile.OpenRead(input))
            using (var dst = ZipFile.Open(output, ZipArchiveMode.Create))
            {
                foreach (var entry in src.Entries)
                {
                    ct.ThrowIfCancellationRequested();
                    bool isMimetype = entry.FullName == "mimetype"; // ODF: must stay first and stored
                    byte[] data;
                    using (var es = entry.Open())
                    using (var ms = new MemoryStream())
                    {
                        es.CopyTo(ms);
                        data = ms.ToArray();
                    }

                    if (IsPackagePicture(entry.FullName))
                    {
                        try { data = ShrinkPicture(entry.FullName, data, maxSide, quality); }
                        catch (Exception ex) { AppLog.Warn($"Office picture kept as is ({entry.FullName}): {ex.Message}"); }
                    }

                    var target = dst.CreateEntry(entry.FullName, isMimetype ? CompressionLevel.NoCompression : CompressionLevel.SmallestSize);
                    target.LastWriteTime = entry.LastWriteTime;
                    using var ts = target.Open();
                    ts.Write(data);
                }
            }
            return new DocumentResult(true, string.Empty, output);
        }
        catch (OperationCanceledException) { throw; }
        catch (InvalidDataException)
        {
            return new DocumentResult(false, "فایل رمزدار یا خراب است");
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Office compression failed for {input}: {ex}");
            return new DocumentResult(false, ex.Message);
        }
    }

    private static bool IsPackagePicture(string name)
    {
        string lower = name.ToLowerInvariant();
        bool inMedia = lower.Contains("/media/") || lower.StartsWith("pictures/");
        return inMedia && (lower.EndsWith(".jpg") || lower.EndsWith(".jpeg") || lower.EndsWith(".png"));
    }

    /// <summary>Downscales/re-encodes a picture inside a package; keeps the original bytes unless the result is smaller.</summary>
    private static byte[] ShrinkPicture(string name, byte[] data, int maxSide, int quality)
    {
        var source = DecodeBitmap(data);
        if (source == null) return data;
        bool png = name.EndsWith(".png", StringComparison.OrdinalIgnoreCase);
        int longSide = Math.Max(source.PixelWidth, source.PixelHeight);
        if (longSide > maxSide)
        {
            double f = (double)maxSide / longSide;
            source = new TransformedBitmap(source, new ScaleTransform(f, f));
        }
        else if (png)
        {
            return data; // PNG at its size: WPF cannot beat the original encoder
        }

        byte[] encoded = png ? EncodePng(source) : EncodeJpeg(source, quality);
        return encoded.Length < data.Length * 0.95 ? encoded : data;
    }

    // ------------------------------------------------------------------ PDF merge / images → PDF / PDF → images

    public static DocumentResult MergePdfs(IReadOnlyList<string> inputs, string output, CancellationToken ct = default)
    {
        try
        {
            using var result = new PdfDocument();
            foreach (var file in inputs)
            {
                ct.ThrowIfCancellationRequested();
                using var src = PdfReader.Open(file, PdfDocumentOpenMode.Import);
                foreach (var page in src.Pages) result.AddPage(page);
            }
            if (result.PageCount == 0) return new DocumentResult(false, "هیچ صفحه‌ای پیدا نشد");
            result.Options.CompressContentStreams = true;
            result.Save(output);
            return new DocumentResult(true, string.Empty, output);
        }
        catch (OperationCanceledException) { throw; }
        catch (PdfReaderException) { return new DocumentResult(false, "یکی از PDFها رمزدار یا خراب است"); }
        catch (Exception ex)
        {
            AppLog.Warn("PDF merge failed: " + ex);
            return new DocumentResult(false, ex.Message);
        }
    }

    // ------------------------------------------------------------------ page tools: split / rotate / select / password

    /// <summary>Each page as its own PDF (name-01.pdf …) in a "name_split" folder.</summary>
    public static DocumentResult SplitPdf(string input, string outputDir, CancellationToken ct = default)
    {
        try
        {
            using var src = PdfReader.Open(input, PdfDocumentOpenMode.Import);
            if (src.PageCount == 0) return new DocumentResult(false, "PDF صفحه‌ای ندارد");
            Directory.CreateDirectory(outputDir);
            string baseName = Path.GetFileNameWithoutExtension(input);
            int digits = Math.Max(2, src.PageCount.ToString().Length);
            for (int i = 0; i < src.PageCount; i++)
            {
                ct.ThrowIfCancellationRequested();
                using var one = new PdfDocument();
                one.AddPage(src.Pages[i]);
                one.Options.CompressContentStreams = true;
                one.Save(Path.Combine(outputDir, $"{baseName}-{(i + 1).ToString().PadLeft(digits, '0')}.pdf"));
            }
            return new DocumentResult(true, string.Empty, outputDir);
        }
        catch (OperationCanceledException) { throw; }
        catch (PdfReaderException) { return new DocumentResult(false, "PDF رمزدار یا خراب است؛ اول رمزش را بردارید"); }
        catch (Exception ex) { AppLog.Warn("PDF split failed: " + ex.Message); return new DocumentResult(false, ex.Message); }
    }

    /// <summary>Rotates every page clockwise by <paramref name="degrees"/> (multiple of 90).</summary>
    public static DocumentResult RotatePdf(string input, string output, int degrees, CancellationToken ct = default)
    {
        try
        {
            using var doc = PdfReader.Open(input, PdfDocumentOpenMode.Modify);
            foreach (var page in doc.Pages)
            {
                ct.ThrowIfCancellationRequested();
                page.Rotate = ((page.Rotate + degrees) % 360 + 360) % 360;
            }
            doc.Save(output);
            return new DocumentResult(true, string.Empty, output);
        }
        catch (OperationCanceledException) { throw; }
        catch (PdfReaderException) { return new DocumentResult(false, "PDF رمزدار یا خراب است؛ اول رمزش را بردارید"); }
        catch (Exception ex) { AppLog.Warn("PDF rotate failed: " + ex.Message); return new DocumentResult(false, ex.Message); }
    }

    /// <summary>
    /// Page list from text such as "3, 1-2, 9-7": numbers and ranges (backwards ranges reverse the order),
    /// Persian/Arabic digits and separators (، ؛ space) accepted. Pages outside 1..count are an error.
    /// </summary>
    public static List<int> ParsePageSpec(string spec, int pageCount)
    {
        var pages = new List<int>();
        string normalized = new string((spec ?? string.Empty).Select(c => c switch
        {
            >= '۰' and <= '۹' => (char)('0' + (c - '۰')),
            >= '٠' and <= '٩' => (char)('0' + (c - '٠')),
            '،' or '؛' or ';' or ' ' => ',',
            '–' or '—' or '_' => '-',
            _ => c
        }).ToArray());
        foreach (var part in normalized.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var bounds = part.Split('-', StringSplitOptions.TrimEntries);
            if (bounds.Length == 1 && int.TryParse(bounds[0], out int single)) { Check(single); pages.Add(single); continue; }
            if (bounds.Length == 2)
            {
                int a = bounds[0].Length == 0 ? 1 : int.TryParse(bounds[0], out int x) ? x : throw new FormatException(part);
                int b = bounds[1].Length == 0 ? pageCount : int.TryParse(bounds[1], out int y) ? y : throw new FormatException(part);
                Check(a); Check(b);
                int step = a <= b ? 1 : -1;
                for (int p = a; p != b + step; p += step) pages.Add(p);
                continue;
            }
            throw new FormatException(part);
        }
        if (pages.Count == 0) throw new FormatException("empty");
        return pages;

        void Check(int p)
        {
            if (p < 1 || p > pageCount) throw new ArgumentOutOfRangeException(nameof(spec), $"صفحهٔ {p} وجود ندارد (این PDF {pageCount} صفحه دارد).");
        }
    }

    /// <summary>New PDF with the listed pages in the listed order (extract, reorder, drop or repeat pages).</summary>
    public static DocumentResult ExtractPages(string input, string output, string spec, CancellationToken ct = default)
    {
        try
        {
            using var src = PdfReader.Open(input, PdfDocumentOpenMode.Import);
            List<int> pages;
            try { pages = ParsePageSpec(spec, src.PageCount); }
            catch (ArgumentOutOfRangeException ex) { return new DocumentResult(false, ex.Message.Split(" (Parameter")[0]); }
            catch (FormatException) { return new DocumentResult(false, "شمارهٔ صفحه‌ها را مثل «1-3, 5, 9-7» بنویسید."); }
            using var result = new PdfDocument();
            foreach (int p in pages)
            {
                ct.ThrowIfCancellationRequested();
                result.AddPage(src.Pages[p - 1]);
            }
            result.Options.CompressContentStreams = true;
            result.Save(output);
            return new DocumentResult(true, string.Empty, output);
        }
        catch (OperationCanceledException) { throw; }
        catch (PdfReaderException) { return new DocumentResult(false, "PDF رمزدار یا خراب است؛ اول رمزش را بردارید"); }
        catch (Exception ex) { AppLog.Warn("PDF page selection failed: " + ex.Message); return new DocumentResult(false, ex.Message); }
    }

    public const string NonAsciiPasswordMessage = "رمز PDF را با حروف و اعداد انگلیسی بنویسید (رمزگذاری AES-256 حروف فارسی را نمی‌پذیرد).";

    /// <summary>Persian/Arabic digits become ASCII digits, so "۱۲۳۴" typed on a Persian keyboard means 1234 everywhere.</summary>
    public static string NormalizePassword(string? password) => new((password ?? string.Empty).Select(c => c switch
    {
        >= '۰' and <= '۹' => (char)('0' + (c - '۰')),
        >= '٠' and <= '٩' => (char)('0' + (c - '٠')),
        _ => c
    }).ToArray());

    public static bool IsAsciiPassword(string password) => password.All(c => c is >= ' ' and <= '~');

    /// <summary>Encrypts with AES-256; the password is needed to open the file (printing and copying stay allowed).</summary>
    public static DocumentResult ProtectPdf(string input, string output, string password, CancellationToken ct = default)
    {
        password = NormalizePassword(password);
        if (string.IsNullOrEmpty(password)) return new DocumentResult(false, "رمز خالی است");
        if (!IsAsciiPassword(password)) return new DocumentResult(false, NonAsciiPasswordMessage);
        try
        {
            using var doc = PdfReader.Open(input, PdfDocumentOpenMode.Modify);
            ct.ThrowIfCancellationRequested();
            doc.SecuritySettings.UserPassword = password;
            doc.SecuritySettings.OwnerPassword = password;
            doc.SecurityHandler.SetEncryptionToV5();
            doc.Save(output);
            return new DocumentResult(true, string.Empty, output);
        }
        catch (OperationCanceledException) { throw; }
        catch (PdfReaderException) { return new DocumentResult(false, "این PDF از قبل رمز دارد یا خراب است"); }
        catch (Exception ex) { AppLog.Warn("PDF protect failed: " + ex.Message); return new DocumentResult(false, ex.Message); }
    }

    /// <summary>Opens a password-protected PDF with its password and saves an unencrypted copy.</summary>
    public static DocumentResult UnlockPdf(string input, string output, string password, CancellationToken ct = default)
    {
        try
        {
            password = NormalizePassword(password);
            using var doc = PdfReader.Open(input, password, PdfDocumentOpenMode.Modify);
            ct.ThrowIfCancellationRequested();
            doc.SecurityHandler.SetEncryptionToNoneAndResetPasswords();
            doc.Save(output);
            return new DocumentResult(true, string.Empty, output);
        }
        catch (OperationCanceledException) { throw; }
        catch (PdfReaderException) { return new DocumentResult(false, "رمز اشتباه است یا PDF خراب است"); }
        catch (Exception ex) { AppLog.Warn("PDF unlock failed: " + ex.Message); return new DocumentResult(false, ex.Message.Contains("password", StringComparison.OrdinalIgnoreCase) ? "رمز اشتباه است" : ex.Message); }
    }

    /// <summary>Renders one PDF page to an image stream (PNG) at the given dpi with Windows' PDF renderer.</summary>
    internal static async Task<Windows.Storage.Streams.InMemoryRandomAccessStream> RenderPdfPageAsync(Windows.Data.Pdf.PdfPage page, double dpi)
    {
        double scale = dpi / 72.0;
        var ras = new Windows.Storage.Streams.InMemoryRandomAccessStream();
        await page.RenderToStreamAsync(ras, new Windows.Data.Pdf.PdfPageRenderOptions
        {
            DestinationWidth = (uint)Math.Max(1, Math.Round(page.Size.Width * scale)),
            DestinationHeight = (uint)Math.Max(1, Math.Round(page.Size.Height * scale)),
            BackgroundColor = Windows.UI.Color.FromArgb(255, 255, 255, 255)
        });
        ras.Seek(0);
        return ras;
    }

    /// <summary>One A4 page per image (orientation follows the image), fitted with a small margin.</summary>
    public static DocumentResult ImagesToPdf(IReadOnlyList<string> images, string output, CancellationToken ct = default)
    {
        try
        {
            using var doc = new PdfDocument();
            doc.Info.Title = Path.GetFileNameWithoutExtension(output);
            int added = 0;
            foreach (var file in images)
            {
                ct.ThrowIfCancellationRequested();
                var bmp = LoadOriented(file);
                if (bmp == null) continue;

                int longSide = Math.Max(bmp.PixelWidth, bmp.PixelHeight);
                if (longSide > 2480)
                {
                    double f = 2480.0 / longSide;
                    bmp = new TransformedBitmap(bmp, new ScaleTransform(f, f));
                }

                bool alpha = bmp.Format.Masks.Count == 4 || bmp.Format == PixelFormats.Bgra32 || bmp.Format == PixelFormats.Pbgra32;
                using var ms = new MemoryStream(alpha ? EncodePng(bmp) : EncodeJpeg(bmp, 88));
                using var ximg = XImage.FromStream(ms);

                var page = doc.AddPage();
                page.Size = PdfSharp.PageSize.A4;
                page.Orientation = bmp.PixelWidth > bmp.PixelHeight ? PdfSharp.PageOrientation.Landscape : PdfSharp.PageOrientation.Portrait;
                using var g = XGraphics.FromPdfPage(page);
                double margin = 18;
                double pw = page.Width.Point - margin * 2, ph = page.Height.Point - margin * 2;
                double scale = Math.Min(pw / bmp.PixelWidth, ph / bmp.PixelHeight);
                double w = bmp.PixelWidth * scale, h = bmp.PixelHeight * scale;
                g.DrawImage(ximg, margin + (pw - w) / 2, margin + (ph - h) / 2, w, h);
                added++;
            }
            if (added == 0) return new DocumentResult(false, "هیچ تصویری خوانده نشد");
            doc.Save(output);
            return new DocumentResult(true, string.Empty, output);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            AppLog.Warn("Images to PDF failed: " + ex);
            return new DocumentResult(false, ex.Message);
        }
    }

    /// <summary>Renders every page to JPG (about 150 dpi) in a "name_pages" folder next to the PDF.</summary>
    public static async Task<DocumentResult> PdfToImagesAsync(string input, string outputDir, IProgress<double>? progress, CancellationToken ct)
    {
        try
        {
            var file = await Windows.Storage.StorageFile.GetFileFromPathAsync(input);
            var pdf = await Windows.Data.Pdf.PdfDocument.LoadFromFileAsync(file);
            if (pdf.PageCount == 0) return new DocumentResult(false, "PDF صفحه‌ای ندارد");
            Directory.CreateDirectory(outputDir);
            int digits = Math.Max(2, pdf.PageCount.ToString().Length);
            for (uint i = 0; i < pdf.PageCount; i++)
            {
                ct.ThrowIfCancellationRequested();
                using var page = pdf.GetPage(i);
                double scale = 150.0 / 72.0;
                using var ras = new Windows.Storage.Streams.InMemoryRandomAccessStream();
                await page.RenderToStreamAsync(ras, new Windows.Data.Pdf.PdfPageRenderOptions
                {
                    DestinationWidth = (uint)Math.Max(1, Math.Round(page.Size.Width * scale)),
                    DestinationHeight = (uint)Math.Max(1, Math.Round(page.Size.Height * scale)),
                    BackgroundColor = Windows.UI.Color.FromArgb(255, 255, 255, 255)
                });
                ras.Seek(0);
                using var net = ras.AsStreamForRead();
                using var png = new MemoryStream();
                await net.CopyToAsync(png, ct);
                var bmp = DecodeBitmap(png.ToArray());
                if (bmp == null) continue;
                string name = Path.Combine(outputDir, $"page-{(i + 1).ToString().PadLeft(digits, '0')}.jpg");
                await File.WriteAllBytesAsync(name, EncodeJpeg(bmp, 90), ct);
                progress?.Report((i + 1.0) / pdf.PageCount);
            }
            return new DocumentResult(true, string.Empty, outputDir);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            AppLog.Warn($"PDF to images failed for {input}: {ex.Message}");
            return new DocumentResult(false, "PDF رمزدار یا خراب است");
        }
    }

    // ------------------------------------------------------------------ bitmap helpers

    private static BitmapSource? DecodeBitmap(byte[] data)
    {
        try
        {
            using var ms = new MemoryStream(data);
            var decoder = BitmapDecoder.Create(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            var frame = decoder.Frames[0];
            frame.Freeze();
            return frame;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Loads an image and applies its EXIF orientation so phone photos are not sideways in the PDF.</summary>
    private static BitmapSource? LoadOriented(string path)
    {
        try
        {
            var bytes = File.ReadAllBytes(path);
            using var ms = new MemoryStream(bytes);
            var decoder = BitmapDecoder.Create(ms, BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
            BitmapSource frame = decoder.Frames[0];
            ushort orientation = 1;
            try
            {
                if (decoder.Frames[0].Metadata is BitmapMetadata md && md.GetQuery("System.Photo.Orientation") is ushort o) orientation = o;
            }
            catch { }
            double angle = orientation switch { 3 => 180, 6 => 90, 8 => 270, _ => 0 };
            if (angle != 0) frame = new TransformedBitmap(frame, new RotateTransform(angle));
            frame.Freeze();
            return frame;
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Image skipped for PDF ({path}): {ex.Message}");
            return null;
        }
    }

    private static byte[] EncodeJpeg(BitmapSource source, int quality)
    {
        if (source.Format == PixelFormats.Bgra32 || source.Format == PixelFormats.Pbgra32 || source.Format.Masks.Count == 4)
            source = FlattenOnWhite(source);
        var enc = new JpegBitmapEncoder { QualityLevel = Math.Clamp(quality, 20, 98) };
        enc.Frames.Add(BitmapFrame.Create(source));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    private static byte[] EncodePng(BitmapSource source)
    {
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(source));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    /// <summary>Blends transparent pixels onto white in plain memory (no visuals, so it runs on worker threads).</summary>
    private static BitmapSource FlattenOnWhite(BitmapSource source)
    {
        var bgra = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        int w = bgra.PixelWidth, h = bgra.PixelHeight;
        var px = new byte[w * h * 4];
        bgra.CopyPixels(px, w * 4, 0);
        var rgb = new byte[w * h * 3];
        for (int i = 0, j = 0; i < px.Length; i += 4, j += 3)
        {
            int a = px[i + 3];
            rgb[j] = (byte)((px[i] * a + 255 * (255 - a)) / 255);
            rgb[j + 1] = (byte)((px[i + 1] * a + 255 * (255 - a)) / 255);
            rgb[j + 2] = (byte)((px[i + 2] * a + 255 * (255 - a)) / 255);
        }
        var result = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr24, null, rgb, w * 3);
        result.Freeze();
        return result;
    }
}
