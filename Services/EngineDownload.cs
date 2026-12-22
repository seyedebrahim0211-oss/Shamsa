using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;

namespace Shamsa.Services;

/// <summary>A media engine fetched on demand: one pinned zip, accepted only with exactly this SHA-256.</summary>
/// <param name="Folder">Folder inside the zip whose content is kept ("bin/" may sit under a top folder).</param>
/// <param name="Required">File that must exist after extraction.</param>
public sealed record EnginePackage(string Title, string FileName, string Url, string Sha256, long Size, string Folder, string Required);

/// <summary>Downloads, verifies and unpacks an <see cref="EnginePackage"/>. Nothing is touched until the hash matches.</summary>
public static class EngineDownload
{
    private static readonly HttpClient Http = CreateClient();
    private static readonly SemaphoreSlim Gate = new(1, 1);

    private static HttpClient CreateClient()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromMinutes(2) }; // until the headers arrive; the body has no limit
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Negarkhaneh/3");
        return http;
    }

    public static async Task<(bool Success, string Message)> InstallAsync(EnginePackage package, string destination,
        IProgress<string>? progress = null, CancellationToken ct = default)
    {
        string zip = destination + "." + Guid.NewGuid().ToString("N") + ".zip";
        bool entered = false;
        try
        {
            await Gate.WaitAsync(ct);
            entered = true;
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            var sources = new List<string> { package.Url };
            if (UpdateService.MirrorBase is { } mirror) sources.Add(mirror + "/" + package.FileName);
            for (int i = 0; ; i++)
            {
                try
                {
                    progress?.Report(i == 0 ? $"در حال اتصال برای دریافت {package.Title}…" : "سرور اصلی در دسترس نبود؛ تلاش با آینهٔ شما…");
                    await FetchAsync(package, sources[i], zip, progress, ct);
                    break;
                }
                catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException && i + 1 < sources.Count)
                {
                    AppLog.Warn($"{package.Title} from {sources[i]}: {ex.Message}");
                }
            }
            progress?.Report($"در حال باز کردن {package.Title}…");
            await Task.Run(() => Extract(package, zip, destination), ct);
            return (true, $"{package.Title} آمادهٔ استفاده است.");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return (false, $"دانلود {package.Title} لغو شد.");
        }
        catch (Exception ex)
        {
            AppLog.Error($"{package.Title} install failed", ex);
            return (false, $"خطا در نصب {package.Title}: {ex.Message}");
        }
        finally
        {
            try { File.Delete(zip); } catch { }
            if (entered) Gate.Release();
        }
    }

    private static async Task FetchAsync(EnginePackage package, string url, string zip, IProgress<string>? progress, CancellationToken ct)
    {
        using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using (var file = new FileStream(zip, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
        await using (var stream = await response.Content.ReadAsStreamAsync(ct))
        {
            var buffer = new byte[81920];
            long total = 0;
            int last = -1, read;
            while ((read = await stream.ReadAsync(buffer, ct)) > 0)
            {
                total += read;
                if (total > package.Size) throw new InvalidDataException("حجم فایل با نسخهٔ رسمی مطابقت ندارد.");
                hash.AppendData(buffer, 0, read);
                await file.WriteAsync(buffer.AsMemory(0, read), ct);
                int percent = (int)(total * 100 / package.Size);
                if (percent == last) continue;
                last = percent;
                progress?.Report($"دانلود {package.Title}: {percent}٪ ({FileKinds.FormatSize(total)} از {FileKinds.FormatSize(package.Size)})");
            }
        }
        if (!Convert.ToHexString(hash.GetHashAndReset()).Equals(package.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("فایل دانلودشده همان نسخهٔ رسمی نیست (SHA-256)؛ نصب نشد.");
    }

    /// <summary>Unpacks next to the destination first, so a failure leaves the previous engine working.</summary>
    internal static void Extract(EnginePackage package, string zip, string destination)
    {
        string staged = destination + ".new";
        if (Directory.Exists(staged)) Directory.Delete(staged, recursive: true);
        string root = Path.GetFullPath(staged) + Path.DirectorySeparatorChar;
        try
        {
            using (var archive = ZipFile.OpenRead(zip))
                foreach (var entry in archive.Entries)
                {
                    string name = entry.FullName.Replace('\\', '/');
                    int at = name.StartsWith(package.Folder, StringComparison.OrdinalIgnoreCase) ? 0 : name.IndexOf("/" + package.Folder, StringComparison.OrdinalIgnoreCase) + 1;
                    if (at == 0 && !name.StartsWith(package.Folder, StringComparison.OrdinalIgnoreCase)) continue;
                    string relative = name[(at + package.Folder.Length)..];
                    if (relative.Length == 0 || relative.EndsWith('/') || relative.EndsWith(".lib", StringComparison.OrdinalIgnoreCase)
                        || relative.StartsWith("include/", StringComparison.OrdinalIgnoreCase)) continue;
                    string target = Path.GetFullPath(Path.Combine(staged, relative));
                    if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("مسیر نامعتبر داخل بسته.");
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    entry.ExtractToFile(target, overwrite: true);
                }
            if (!File.Exists(Path.Combine(staged, package.Required))) throw new InvalidDataException($"{package.Required} داخل بسته پیدا نشد.");
            if (Directory.Exists(destination)) Directory.Delete(destination, recursive: true);
            Directory.Move(staged, destination);
        }
        finally
        {
            try { if (Directory.Exists(staged)) Directory.Delete(staged, recursive: true); } catch { }
        }
    }
}
