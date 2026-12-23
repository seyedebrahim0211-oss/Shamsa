using System.Text.Json;

namespace Shamsa.Services.Transfer;

internal sealed class TrustedDevice
{
    /// <summary>SHA-256 of the device's certificate.</summary>
    public string Fingerprint { get; set; } = "";
    public string Name { get; set; } = "";
    public DateTime AddedUtc { get; set; }
}

/// <summary>Nearby-transfer preferences, kept apart from the main settings file.</summary>
internal sealed class TransferSettings
{
    public string Alias { get; set; } = "";
    public string SaveFolder { get; set; } = "";
    /// <summary>Stay visible to phones from the tray even when the transfer window is closed.</summary>
    public bool AlwaysOn { get; set; }
    /// <summary>Open the folder after an incoming batch finishes.</summary>
    public bool OpenFolderWhenDone { get; set; } = true;
    /// <summary>Photos, videos, documents, … each go to their own folder inside the receive folder.</summary>
    public bool SortByKind { get; set; } = true;
    /// <summary>Put received files on the clipboard, ready to paste.</summary>
    public bool CopyWhenDone { get; set; }
    /// <summary>System-wide shortcut that brings up the receive page (Ctrl+Alt+D); key 0 = none.</summary>
    public uint HotkeyModifiers { get; set; } = TransferShortcut.DefaultModifiers;
    public int HotkeyKey { get; set; } = TransferShortcut.DefaultKey;
    /// <summary>Optional receive PIN (LocalSend "?pin="): when set, other apps must send it before anything is shown or received.</summary>
    public string ReceivePin { get; set; } = "";
    /// <summary>Devices whose files are saved without a question. Recognised by their certificate, never by name.</summary>
    public List<TrustedDevice> Trusted { get; set; } = [];

    public static bool IsTrusted(string? fingerprint)
    {
        if (string.IsNullOrEmpty(fingerprint)) return false;
        lock (Gate) return Current.Trusted.Any(t => t.Fingerprint.Equals(fingerprint, StringComparison.OrdinalIgnoreCase));
    }

    public static void Trust(string fingerprint, string name) => Update(t =>
    {
        t.Trusted = [.. t.Trusted.Where(d => !d.Fingerprint.Equals(fingerprint, StringComparison.OrdinalIgnoreCase)),
            new TrustedDevice { Fingerprint = fingerprint.ToLowerInvariant(), Name = name, AddedUtc = DateTime.UtcNow }];
    });

    public static void Forget(string fingerprint) => Update(t => t.Trusted = t.Trusted.Where(d => !d.Fingerprint.Equals(fingerprint, StringComparison.OrdinalIgnoreCase)).ToList());

    /// <summary>Reads the file again (after a backup was put back).</summary>
    public static void Reload() { lock (Gate) _current = null; }

    static string FilePath => Path.Combine(AppPaths.DataDir, "transfer.json");
    static TransferSettings? _current;
    static readonly object Gate = new();

    public static string DefaultAlias()
    {
        var name = Environment.MachineName;
        return "نگارخانه · " + (name.Length > 24 ? name[..24] : name);
    }

    public static string DefaultFolder() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "Negarkhaneh");

    public static TransferSettings Current
    {
        get
        {
            lock (Gate)
            {
                if (_current != null) return _current;
                try { _current = JsonSerializer.Deserialize<TransferSettings>(File.ReadAllText(FilePath)); }
                catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
                _current ??= new TransferSettings();
                if (string.IsNullOrWhiteSpace(_current.Alias)) _current.Alias = DefaultAlias();
                if (string.IsNullOrWhiteSpace(_current.SaveFolder)) _current.SaveFolder = DefaultFolder();
                _current.ReceivePin ??= "";
                _current.Trusted = (_current.Trusted ?? []).Where(d => d is { Fingerprint.Length: 64 }).ToList();
                return _current;
            }
        }
    }

    public static void Update(Action<TransferSettings> change)
    {
        lock (Gate)
        {
            change(Current);
            try
            {
                Directory.CreateDirectory(AppPaths.DataDir);
                // Written beside and swapped in: a crash or power cut must not leave half a file.
                File.WriteAllText(FilePath + ".tmp", JsonSerializer.Serialize(Current, new JsonSerializerOptions { WriteIndented = true }));
                File.Move(FilePath + ".tmp", FilePath, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppLog.Warn("Transfer settings not saved: " + ex.Message); }
        }
    }
}
