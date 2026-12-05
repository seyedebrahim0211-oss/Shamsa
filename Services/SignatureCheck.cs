using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;

namespace Shamsa.Services;

/// <summary>
/// Authenticode checks for downloaded installers (WinVerifyTrust, offline: no revocation lookups so an
/// update never hangs on a blocked network). Policy: once the running app is signed, an update must be
/// signed by the same publisher; unsigned builds rely on the SHA-256 manifest alone.
/// </summary>
public static class SignatureCheck
{
    public sealed record Result(bool IsSigned, bool IsTrusted, string? Subject);

    public static Result Check(string? path)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return new Result(false, false, null);
        string? subject = null;
        try
        {
#pragma warning disable SYSLIB0057 // CreateFromSignedFile: the supported way to read an Authenticode signer
            using var cert = new X509Certificate2(X509Certificate.CreateFromSignedFile(path));
#pragma warning restore SYSLIB0057
            subject = cert.Subject;
        }
        catch { return new Result(false, false, null); }
        return new Result(true, Verify(path) == 0, subject);
    }

    /// <summary>
    /// Decides whether an installer may run: when <paramref name="current"/> is trusted, the installer must be
    /// trusted and from the same subject. Returns null when allowed, otherwise the reason.
    /// </summary>
    public static string? UpdatePolicy(Result current, Result installer)
    {
        if (!current.IsTrusted) return null; // unsigned app: the SHA-256 manifest is the check
        if (!installer.IsSigned) return "نسخهٔ جدید امضای دیجیتال ندارد، در حالی که نسخهٔ نصب‌شده امضا دارد.";
        if (!installer.IsTrusted) return "امضای دیجیتال نسخهٔ جدید معتبر نیست.";
        if (!string.Equals(current.Subject, installer.Subject, StringComparison.OrdinalIgnoreCase))
            return "ناشر امضاکنندهٔ نسخهٔ جدید با نسخهٔ نصب‌شده یکی نیست.";
        return null;
    }

    // ------------------------------------------------------------------ WinVerifyTrust

    private static readonly Guid GenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WintrustFileInfo
    {
        public uint cbStruct;
        [MarshalAs(UnmanagedType.LPWStr)] public string pcwszFilePath;
        public IntPtr hFile;
        public IntPtr pgKnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WintrustData
    {
        public uint cbStruct;
        public IntPtr pPolicyCallbackData;
        public IntPtr pSIPClientData;
        public uint dwUIChoice;
        public uint fdwRevocationChecks;
        public uint dwUnionChoice;
        public IntPtr pFile;
        public uint dwStateAction;
        public IntPtr hWVTStateData;
        public IntPtr pwszURLReference;
        public uint dwProvFlags;
        public uint dwUIContext;
        public IntPtr pSignatureSettings;
    }

    [DllImport("wintrust.dll", ExactSpelling = true, SetLastError = false, CharSet = CharSet.Unicode)]
    private static extern int WinVerifyTrust(IntPtr hwnd, [MarshalAs(UnmanagedType.LPStruct)] Guid action, ref WintrustData data);

    private static int Verify(string path)
    {
        var file = new WintrustFileInfo { cbStruct = (uint)Marshal.SizeOf<WintrustFileInfo>(), pcwszFilePath = path };
        IntPtr pFile = Marshal.AllocHGlobal(Marshal.SizeOf<WintrustFileInfo>());
        try
        {
            Marshal.StructureToPtr(file, pFile, false);
            var data = new WintrustData
            {
                cbStruct = (uint)Marshal.SizeOf<WintrustData>(),
                dwUIChoice = 2,              // WTD_UI_NONE
                fdwRevocationChecks = 0,     // WTD_REVOKE_NONE
                dwUnionChoice = 1,           // WTD_CHOICE_FILE
                pFile = pFile,
                dwStateAction = 0,
                dwProvFlags = 0x00001000     // WTD_CACHE_ONLY_URL_RETRIEVAL: never go online
            };
            return WinVerifyTrust(IntPtr.Zero, GenericVerifyV2, ref data);
        }
        catch { return -1; }
        finally
        {
            Marshal.DestroyStructure<WintrustFileInfo>(pFile);
            Marshal.FreeHGlobal(pFile);
        }
    }
}
