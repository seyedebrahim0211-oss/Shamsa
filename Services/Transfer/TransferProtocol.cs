using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Shamsa.Services.Transfer;

/// <summary>
/// LocalSend protocol v2 wire types (https://github.com/localsend/protocol). Negarkhaneh speaks this protocol,
/// so the free LocalSend app on Android/iOS sees the PC in its "nearby devices" list and can send or receive.
/// </summary>
internal sealed record DeviceInfo
{
    [JsonPropertyName("alias")] public string Alias { get; init; } = "";
    [JsonPropertyName("version")] public string Version { get; init; } = TransferProtocol.Version;
    [JsonPropertyName("deviceModel")] public string? DeviceModel { get; init; }
    [JsonPropertyName("deviceType")] public string? DeviceType { get; init; }
    [JsonPropertyName("fingerprint")] public string Fingerprint { get; init; } = "";
    [JsonPropertyName("port")] public int? Port { get; init; }
    [JsonPropertyName("protocol")] public string? Protocol { get; init; }
    [JsonPropertyName("download")] public bool? Download { get; init; }
    [JsonPropertyName("announce")] public bool? Announce { get; init; }
}

internal sealed record FileMetadata
{
    [JsonPropertyName("modified")] public string? Modified { get; init; }
    [JsonPropertyName("accessed")] public string? Accessed { get; init; }
}

internal sealed record FileDto
{
    [JsonPropertyName("id")] public string Id { get; init; } = "";
    [JsonPropertyName("fileName")] public string FileName { get; init; } = "";
    [JsonPropertyName("size")] public long Size { get; init; }
    [JsonPropertyName("fileType")] public string? FileType { get; init; }
    [JsonPropertyName("sha256")] public string? Sha256 { get; init; }
    [JsonPropertyName("preview")] public string? Preview { get; init; }
    [JsonPropertyName("metadata")] public FileMetadata? Metadata { get; init; }
}

internal sealed record PrepareUploadRequest
{
    [JsonPropertyName("info")] public DeviceInfo Info { get; init; } = new();
    [JsonPropertyName("files")] public Dictionary<string, FileDto> Files { get; init; } = new();
}

internal sealed record PrepareUploadResponse
{
    [JsonPropertyName("sessionId")] public string SessionId { get; init; } = "";
    [JsonPropertyName("files")] public Dictionary<string, string> Files { get; init; } = new();
}

/// <summary>A device found on the network (phone running LocalSend, another PC, …).</summary>
internal sealed record Peer(string Fingerprint, string Alias, string? Model, string Type, IPAddress Address, int Port, string Protocol)
{
    public DateTime LastSeen { get; init; } = DateTime.UtcNow;
    public bool IsMobile => Type is "mobile";
    public string BaseUrl => $"{Protocol}://{Address}:{Port}";
    /// <summary>Short tag like LocalSend's "#45": the last octet of the IP address.</summary>
    public string Tag => "#" + Address.GetAddressBytes()[^1].ToString(CultureInfo.InvariantCulture);
}

internal static class TransferProtocol
{
    public const string Version = "2.0";
    public const int DefaultPort = 53317;
    public static readonly IPAddress MulticastGroup = IPAddress.Parse("224.0.0.167");
    public const string Api = "/api/localsend/v2";
    public const int MaxFiles = 5000;
    public const long MaxFileSize = 64L << 30;

    public static readonly JsonSerializerOptions Json = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNameCaseInsensitive = true,
    };

    /// <summary>First eight digits of a certificate fingerprint, shown on both devices for comparison (Link.codeOf in the Android app).</summary>
    public static string ShortCode(string fingerprint) =>
        fingerprint.Length < 8 ? fingerprint.ToUpperInvariant() : $"{fingerprint[..4]}-{fingerprint[4..8]}".ToUpperInvariant();

    public static string NormalizeType(string? type) => type?.ToLowerInvariant() switch
    {
        "mobile" or "desktop" or "web" or "headless" or "server" => type!.ToLowerInvariant(),
        _ => "desktop"
    };

    /// <summary>Private IPv4 ranges or loopback: the only peers a transfer server answers.</summary>
    public static bool Trusted(IPAddress? ip)
    {
        if (ip == null) return false;
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        return IPAddress.IsLoopback(ip) || PhoneSession.Local(ip);
    }

    /// <summary>
    /// Turns a sender-supplied name (LocalSend may send "folder/sub/file.jpg") into a safe relative path:
    /// every segment is cleaned, "." and ".." are dropped, and the result can never leave the target folder.
    /// Returns null when nothing usable is left.
    /// </summary>
    public static string? SafeRelativePath(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var invalid = Path.GetInvalidFileNameChars();
        var parts = new List<string>();
        foreach (var raw in name.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            var chars = raw.Where(c => !char.IsControl(c) && CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.Format)
                .Select(c => invalid.Contains(c) ? '_' : c).ToArray();
            var part = new string(chars).Trim().TrimEnd('.', ' ');
            if (part.Length == 0 || part is "." or "..") continue;
            if (part.Length > 120) part = part[..80] + Path.GetExtension(part)[..Math.Min(20, Path.GetExtension(part).Length)];
            if (IsReservedDeviceName(part)) part = "_" + part;
            parts.Add(part);
        }
        // Deeply nested names keep only their last 12 levels.
        return parts.Count == 0 ? null : string.Join(Path.DirectorySeparatorChar, parts.TakeLast(12));
    }

    static bool IsReservedDeviceName(string part)
    {
        var stem = Path.GetFileNameWithoutExtension(part).ToUpperInvariant();
        return stem is "CON" or "PRN" or "AUX" or "NUL" or "CLOCK$"
            || (stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && char.IsDigit(stem[3]));
    }

    /// <summary>Joins a safe relative path under <paramref name="root"/> and picks "name (2).ext" when taken.</summary>
    public static string UniqueTarget(string root, string relative, ISet<string>? reserved = null)
    {
        var full = Path.GetFullPath(Path.Combine(root, relative));
        var rootFull = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase))
            full = Path.Combine(rootFull, Path.GetFileName(relative));
        var dir = Path.GetDirectoryName(full)!;
        var stem = Path.GetFileNameWithoutExtension(full);
        var ext = Path.GetExtension(full);
        var candidate = full;
        for (int n = 2; File.Exists(candidate) || Directory.Exists(candidate) || (reserved?.Contains(candidate) ?? false); n++)
            candidate = Path.Combine(dir, $"{stem} ({n}){ext}");
        reserved?.Add(candidate);
        return candidate;
    }

    public static string MimeOf(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" => "image/jpeg",
        ".png" => "image/png",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        ".heic" => "image/heic",
        ".heif" => "image/heif",
        ".avif" => "image/avif",
        ".tif" or ".tiff" => "image/tiff",
        ".bmp" => "image/bmp",
        ".svg" => "image/svg+xml",
        ".mp4" or ".m4v" => "video/mp4",
        ".3gp" => "video/3gpp",
        ".mov" => "video/quicktime",
        ".mkv" => "video/x-matroska",
        ".webm" => "video/webm",
        ".avi" => "video/x-msvideo",
        ".mp3" => "audio/mpeg",
        ".m4a" => "audio/mp4",
        ".aac" => "audio/aac",
        ".amr" => "audio/amr",
        ".wav" => "audio/wav",
        ".ogg" or ".opus" => "audio/ogg",
        ".flac" => "audio/flac",
        ".pdf" => "application/pdf",
        ".zip" => "application/zip",
        ".rar" => "application/vnd.rar",
        ".7z" => "application/x-7z-compressed",
        ".apk" => "application/vnd.android.package-archive",
        ".txt" => "text/plain",
        ".json" => "application/json",
        ".csv" => "text/csv",
        ".epub" => "application/epub+zip",
        ".doc" => "application/msword",
        ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        ".xls" => "application/vnd.ms-excel",
        ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        ".ppt" => "application/vnd.ms-powerpoint",
        ".pptx" => "application/vnd.openxmlformats-officedocument.presentationml.presentation",
        _ => "application/octet-stream"
    };

    // ------------------------------------------------------------------ Persian formatting

    public static string Fa(long n) => Digits(n.ToString("N0", CultureInfo.InvariantCulture).Replace(",", "٬"));

    public static string Digits(string s)
    {
        var chars = s.ToCharArray();
        for (int i = 0; i < chars.Length; i++)
            if (chars[i] is >= '0' and <= '9') chars[i] = (char)('۰' + (chars[i] - '0'));
            else if (chars[i] == '.') chars[i] = '٫';
        return new string(chars);
    }

    public static string Size(long bytes)
    {
        string[] units = ["بایت", "کیلوبایت", "مگابایت", "گیگابایت", "ترابایت"];
        double v = bytes;
        int u = 0;
        while (v >= 1024 && u < units.Length - 1) { v /= 1024; u++; }
        var num = u == 0 ? bytes.ToString(CultureInfo.InvariantCulture) : v.ToString(v >= 100 ? "0" : "0.#", CultureInfo.InvariantCulture);
        return Digits(num) + " " + units[u];
    }

    public static string Speed(double bytesPerSecond) => Size((long)Math.Max(0, bytesPerSecond)) + "/ث";

    public static string Eta(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{Fa((long)t.TotalHours)} ساعت و {Fa(t.Minutes)} دقیقه"
        : t.TotalMinutes >= 1 ? $"{Fa((long)t.TotalMinutes)} دقیقه و {Fa(t.Seconds)} ثانیه"
        : $"{Fa(Math.Max(1, (long)t.TotalSeconds))} ثانیه";
}
