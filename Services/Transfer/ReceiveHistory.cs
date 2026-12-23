using System.Text.Json;

namespace Shamsa.Services.Transfer;

internal sealed record ReceivedFile(string Path, long Size, string From, DateTime AtUtc);

/// <summary>The latest files that arrived, newest first. Only names and places are kept, on this PC.</summary>
internal static class ReceiveHistory
{
    public const int Max = 60;
    static readonly object Gate = new();
    static List<ReceivedFile>? _items;
    static string? _loadedFrom;

    static string FilePath => Path.Combine(AppPaths.DataDir, "transfer-history.json");

    /// <summary>May be raised on any thread.</summary>
    public static event Action? Changed;

    public static IReadOnlyList<ReceivedFile> All { get { lock (Gate) return Items().ToList(); } }

    static List<ReceivedFile> Items()
    {
        if (_items != null && _loadedFrom == FilePath) return _items;
        _loadedFrom = FilePath;
        try { _items = JsonSerializer.Deserialize<List<ReceivedFile>>(File.ReadAllText(FilePath)); }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { _items = null; }
        return _items = (_items ?? []).Where(i => i is { Path.Length: > 0 }).Take(Max).ToList();
    }

    /// <summary>Remembers what arrived, also when the rest of the batch did not.</summary>
    public static void Add(TransferSession session)
    {
        var arrived = session.Items.Where(i => i.State == TransferState.Done && i.Path != null)
            .Select(i => new ReceivedFile(i.Path!, i.Size, session.PeerAlias, DateTime.UtcNow)).ToList();
        if (arrived.Count > 0) Change(items => items.InsertRange(0, arrived));
    }

    public static void Clear() => Change(items => items.Clear());

    static void Change(Action<List<ReceivedFile>> change)
    {
        lock (Gate)
        {
            var items = Items();
            change(items);
            if (items.Count > Max) items.RemoveRange(Max, items.Count - Max);
            try
            {
                Directory.CreateDirectory(AppPaths.DataDir);
                File.WriteAllText(FilePath + ".tmp", JsonSerializer.Serialize(items));
                File.Move(FilePath + ".tmp", FilePath, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppLog.Warn("Received-files list not saved: " + ex.Message); }
        }
        Changed?.Invoke();
    }

    static readonly HashSet<string> Runnable = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".msi", ".msix", ".appx", ".msixbundle", ".appxbundle", ".appinstaller", ".bat", ".cmd", ".com", ".scr", ".pif", ".cpl", ".ps1", ".psm1", ".vbs", ".vbe", ".js", ".jse",
        ".wsf", ".wsh", ".hta", ".lnk", ".url", ".reg", ".inf", ".jar", ".application", ".appref-ms", ".msc", ".chm", ".iso", ".img", ".vhd", ".vhdx", ".settingcontent-ms", ".library-ms", ".search-ms"
    };

    /// <summary>One click must never start a program somebody has just sent; such a file is only shown in its folder.</summary>
    public static bool SafeToOpen(string path) => Path.GetExtension(path) is { Length: > 1 } ext && !Runnable.Contains(ext);
}
