namespace Shamsa.Services.Transfer;

/// <summary>The system-wide shortcut that opens the receive page of the transfer window.</summary>
internal static class TransferShortcut
{
    public const string Id = "transfer.receive";
    public const uint DefaultModifiers = 0x0003; // Ctrl + Alt
    public const int DefaultKey = 0x44;          // D, like «دریافت»

    /// <summary>Set by the app: shows the receive page, or puts it away when it is already in front.</summary>
    public static Action? Pressed { get; set; }

    /// <summary>True while the user is choosing a new combination: pressing the old one must not move the window.</summary>
    public static bool Choosing { get; set; }

    /// <summary>What the user has to press, or null when there is no working shortcut.</summary>
    public static string? Text => Status is { Result: HotkeyResult.Ok } s ? s.Binding.Display : null;

    public static HotkeyStatus? Status => HotkeyRegistry.All.FirstOrDefault(s => s.Binding.Id == Id);

    /// <summary>UI thread only. Called at start and whenever the choice changes.</summary>
    public static HotkeyResult Apply()
    {
        var s = TransferSettings.Current;
        return HotkeyRegistry.Register(new HotkeyBinding(Id, "انتقال نزدیک", "باز کردن صفحهٔ دریافت", s.HotkeyModifiers, s.HotkeyKey),
            () => { if (!Choosing) Pressed?.Invoke(); });
    }

    public static HotkeyResult Set(uint modifiers, int key)
    {
        TransferSettings.Update(t => { t.HotkeyModifiers = modifiers; t.HotkeyKey = key; });
        return Apply();
    }
}
