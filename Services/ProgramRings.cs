using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Shamsa.Services;

/// <summary>A ring of its own for one program (or a family of them), shown first when that program is in front.</summary>
public sealed class ProgramRing
{
    /// <summary>Process names without ".exe", separated by commas.</summary>
    public string Process { get; set; } = "";
    public string Name { get; set; } = "";
    public bool On { get; set; } = true;
    public List<QuickApp> Items { get; set; } = new();

    public ProgramRing Clone() => new() { Process = Process, Name = Name, On = On, Items = Items.Select(i => i.Clone()).ToList() };

    public bool Fits(string process) => Process.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Contains(process, StringComparer.OrdinalIgnoreCase);
}

public static class ProgramRings
{
    public const int MaxRings = 40;

    private static QuickApp K(string icon, string name, string keys) => new() { Icon = icon, Name = name, Target = KeySender.Prefix + keys };

    public static List<ProgramRing> Defaults() => new()
    {
        new() { Name = "فتوشاپ", Process = "photoshop", Items = { K("✂️", "برش", "C"), K("🖌", "قلم‌مو", "B"), K("🧽", "پاک‌کن", "E"), K("🔄", "تغییر اندازه", "Ctrl+T"),
            K("🌗", "نور", "Ctrl+L"), K("🎨", "رنگ", "Ctrl+U"), K("🔍", "کل تصویر", "Ctrl+0"), K("📤", "خروجی", "Ctrl+Alt+Shift+W") } },
        new() { Name = "ایلوستریتور", Process = "illustrator", Items = { K("🖱", "انتخاب", "V"), K("🖋", "قلم", "P"), K("🔤", "متن", "T"), K("🔗", "گروه", "Ctrl+G"),
            K("⛓", "جدا کردن", "Ctrl+Shift+G"), K("🕸", "خطوط", "Ctrl+Y"), K("🔍", "کل صفحه", "Ctrl+0"), K("💾", "ذخیره", "Ctrl+S") } },
        new() { Name = "پریمیر", Process = "adobe premiere pro", Items = { K("✂️", "برش همین‌جا", "Ctrl+K"), K("🗑", "حذف و بستن جا", "Shift+Delete"), K("⏮", "شروع", "I"), K("⏭", "پایان", "O"),
            K("↩️", "برگشت", "Ctrl+Z"), K("💾", "ذخیره", "Ctrl+S"), K("📤", "خروجی", "Ctrl+M") } },
        new() { Name = "اکسل", Process = "excel", Items = { K("➕", "جمع خودکار", "Alt+="), K("🔽", "فیلتر", "Ctrl+Shift+L"), K("🔢", "قالب خانه", "Ctrl+1"), K("🔎", "جستجو", "Ctrl+F"),
            K("↩️", "برگشت", "Ctrl+Z"), K("💾", "ذخیره", "Ctrl+S"), K("🖨", "چاپ", "Ctrl+P") } },
        new() { Name = "ورد", Process = "winword", Items = { K("🅱", "پررنگ", "Ctrl+B"), K("🎯", "وسط‌چین", "Ctrl+E"), K("🔎", "جستجو", "Ctrl+F"), K("🔁", "جایگزینی", "Ctrl+H"),
            K("↩️", "برگشت", "Ctrl+Z"), K("💾", "ذخیره", "Ctrl+S"), K("📄", "ذخیره با نام", "F12"), K("🖨", "چاپ", "Ctrl+P") } },
        new() { Name = "پاورپوینت", Process = "powerpnt", Items = { K("▶️", "نمایش", "F5"), K("⏯", "از همین‌جا", "Shift+F5"), K("➕", "اسلاید تازه", "Ctrl+M"), K("📑", "تکثیر", "Ctrl+D"),
            K("🔗", "گروه", "Ctrl+G"), K("↩️", "برگشت", "Ctrl+Z"), K("💾", "ذخیره", "Ctrl+S") } },
        // Off at first: in a browser most people want their own apps.
        new() { Name = "مرورگرها", Process = "chrome, msedge, firefox, brave, opera", On = false, Items = { K("➕", "زبانهٔ تازه", "Ctrl+T"), K("♻️", "زبانهٔ بسته‌شده", "Ctrl+Shift+T"), K("⬇️", "دانلودها", "Ctrl+J"),
            K("🕘", "تاریخچه", "Ctrl+H"), K("🔎", "جستجو در صفحه", "Ctrl+F"), K("⛶", "تمام‌صفحه", "F11"), K("🖨", "چاپ", "Ctrl+P") } },
    };

    public static List<ProgramRing> Current() => SettingsService.Current.ProgramRings ?? Defaults();

    public static void Save(IEnumerable<ProgramRing>? rings) => SettingsService.Update(s => s.ProgramRings = rings == null ? null : Clean(rings));

    internal static List<ProgramRing> Clean(IEnumerable<ProgramRing> rings) =>
        rings.Where(r => r != null && !string.IsNullOrWhiteSpace(r.Process)).Take(MaxRings).Select(r => new ProgramRing
        {
            Process = r.Process.Trim(), Name = string.IsNullOrWhiteSpace(r.Name) ? r.Process.Trim() : r.Name.Trim(), On = r.On,
            Items = QuickApps.Clean(r.Items ?? new()).Take(QuickApps.PageSize).ToList()
        }).ToList();

    /// <summary>The ring for a program, or null when it has none, an empty one or one that is switched off.</summary>
    public static ProgramRing? For(string? process) =>
        string.IsNullOrEmpty(process) ? null : Current().FirstOrDefault(r => r.On && r.Items.Count > 0 && r.Fits(process));

    /// <summary>Name of the program a window belongs to, without ".exe".</summary>
    public static string? ProcessOf(IntPtr window)
    {
        if (window == IntPtr.Zero) return null;
        try
        {
            NativeMethods.GetWindowThreadProcessId(window, out uint pid);
            using var p = Process.GetProcessById((int)pid);
            return p.ProcessName;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return null; }
    }
}

/// <summary>Presses a keyboard shortcut in another program.</summary>
public static class KeySender
{
    public const string Prefix = "keys:";

    private static readonly Dictionary<string, ushort> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Space"] = 0x20, ["Enter"] = 0x0D, ["Tab"] = 0x09, ["Esc"] = 0x1B, ["Backspace"] = 0x08, ["Delete"] = 0x2E, ["Del"] = 0x2E, ["Insert"] = 0x2D,
        ["Home"] = 0x24, ["End"] = 0x23, ["PageUp"] = 0x21, ["PageDown"] = 0x22, ["Left"] = 0x25, ["Up"] = 0x26, ["Right"] = 0x27, ["Down"] = 0x28,
        ["="] = 0xBB, ["Plus"] = 0xBB, ["-"] = 0xBD, ["["] = 0xDB, ["]"] = 0xDD, [","] = 0xBC, ["."] = 0xBE, ["/"] = 0xBF, ["\\"] = 0xDC, [";"] = 0xBA, ["'"] = 0xDE, ["`"] = 0xC0,
    };

    /// <summary>"Ctrl+Shift+S" → the keys to hold and the key to press; null when it is not a shortcut.</summary>
    public static (ushort[] Hold, ushort Key)? Parse(string? text)
    {
        var parts = (text ?? "").Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return null;
        var hold = new List<ushort>();
        foreach (var part in parts[..^1])
        {
            ushort vk = part.ToLowerInvariant() switch { "ctrl" or "control" => 0x11, "alt" => 0x12, "shift" => 0x10, "win" => 0x5B, _ => 0 };
            if (vk == 0 || hold.Contains(vk)) return null;
            hold.Add(vk);
        }
        string last = parts[^1];
        ushort key = Names.TryGetValue(last, out var named) ? named
            : last.Length == 1 && char.ToUpperInvariant(last[0]) is var c and (>= 'A' and <= 'Z' or >= '0' and <= '9') ? c
            : last.Length is 2 or 3 && last[0] is 'F' or 'f' && int.TryParse(last[1..], out int f) && f is >= 1 and <= 24 ? (ushort)(0x6F + f) : (ushort)0;
        return key == 0 ? null : (hold.ToArray(), key);
    }

    [StructLayout(LayoutKind.Sequential)] private struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }
    [StructLayout(LayoutKind.Sequential)] private struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }
    [StructLayout(LayoutKind.Explicit)] private struct InputUnion { [FieldOffset(0)] public KEYBDINPUT ki; [FieldOffset(0)] public MOUSEINPUT mi; }
    [StructLayout(LayoutKind.Sequential)] private struct INPUT { public uint type; public InputUnion U; }

    [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint count, INPUT[] inputs, int size);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern uint MapVirtualKeyW(uint code, uint type);

    private static INPUT Press(ushort vk, bool up)
    {
        // Delete, Home, the arrows … are "extended": without the flag they arrive as the keys of the number pad.
        bool extended = vk is >= 0x21 and <= 0x28 or 0x2D or 0x2E or 0x5B;
        return new INPUT { type = 1, U = { ki = new KEYBDINPUT { wVk = vk, wScan = (ushort)MapVirtualKeyW(vk, 0), dwFlags = (up ? 2u : 0) | (extended ? 1u : 0) } } };
    }

    /// <summary>Brings the program back to the front and presses the keys there. False when it did not come to the front.</summary>
    public static async Task<bool> SendAsync(string keys, IntPtr window)
    {
        if (Parse(keys) is not { } parsed || window == IntPtr.Zero) return false;
        SetForegroundWindow(window);
        for (int i = 0; i < 20 && NativeMethods.GetForegroundWindow() != window; i++) await Task.Delay(25);
        // Never type into whatever else happens to be in front.
        if (NativeMethods.GetForegroundWindow() != window) return false;
        // The Alt of Alt+Q may still be down, which would turn "C" into "Alt+C".
        for (int i = 0; i < 40 && new[] { 0x10, 0x11, 0x12, 0x5B, 0x5C }.Any(k => (GetAsyncKeyState(k) & 0x8000) != 0); i++) await Task.Delay(25);
        if (NativeMethods.GetForegroundWindow() != window) return false;
        var inputs = parsed.Hold.Select(k => Press(k, false)).Append(Press(parsed.Key, false)).Append(Press(parsed.Key, true)).Concat(parsed.Hold.Reverse().Select(k => Press(k, true))).ToArray();
        return SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>()) == inputs.Length;
    }
}
