using System.Runtime.InteropServices;

namespace Shamsa.Services.Transfer;

/// <summary>Keeps the PC from going to sleep in the middle of a long transfer. The screen may still switch off.</summary>
internal static class KeepAwake
{
    [DllImport("kernel32.dll")]
    static extern uint SetThreadExecutionState(uint flags);

    static long _last = -60_000;

    /// <summary>Call while bytes are moving; restarts the idle timer of Windows at most twice a minute.</summary>
    public static void Touch()
    {
        long now = Environment.TickCount64, last = Interlocked.Read(ref _last);
        if (now - last < 30_000 || Interlocked.CompareExchange(ref _last, now, last) != last) return;
        SetThreadExecutionState(0x00000001); // ES_SYSTEM_REQUIRED, once
    }
}
