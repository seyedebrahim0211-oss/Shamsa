using System.Text.Json;

namespace Shamsa.Services.Transfer;

/// <summary>Nearby-transfer preferences, kept apart from the main settings file.</summary>
internal sealed class TransferSettings
{
    public string Alias { get; set; } = "";
    public string SaveFolder { get; set; } = "";
    /// <summary>Stay visible to phones from the tray even when the transfer window is closed.</summary>
    public bool AlwaysOn { get; set; }
    /// <summary>Open the folder after an incoming batch finishes.</summary>
    public bool OpenFolderWhenDone { get; set; } = true;
    /// <summary>Optional receive PIN (LocalSend "?pin="): when set, other apps must send it before anything is shown or received.</summary>
    public string ReceivePin { get; set; } = "";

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
                File.WriteAllText(FilePath, JsonSerializer.Serialize(Current, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppLog.Warn("Transfer settings not saved: " + ex.Message); }
        }
    }
}
