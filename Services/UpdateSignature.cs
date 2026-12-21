using System.Security.Cryptography;

namespace Shamsa.Services;

/// <summary>
/// Authenticity of updates: every release ships SHA256SUMS.txt plus SHA256SUMS.txt.sig, an ECDSA P-256
/// signature made with the publisher's offline key (tools/UpdateSigner). Only the public key is in the app,
/// so someone who can replace release assets or a mirror still cannot produce an installer we accept.
/// </summary>
public static class UpdateSignature
{
    /// <summary>SubjectPublicKeyInfo (base64) of the release signing key.</summary>
    public const string PublicKey =
        "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEVq6VnomFYQABytfWdRnHR3yI1oRdx2KaUpunoA2oZRqkSn44iGDaoQIn/naKtEoG6zqdbXO8AIw25YrBrkqwSQ==";

    /// <summary>True when <paramref name="signatureBase64"/> is a valid signature of exactly <paramref name="data"/>.</summary>
    public static bool Verify(byte[] data, string? signatureBase64, string publicKey = PublicKey)
    {
        if (string.IsNullOrWhiteSpace(signatureBase64) || signatureBase64.Length > 512) return false;
        try
        {
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKey), out _);
            return key.VerifyData(data, Convert.FromBase64String(signatureBase64.Trim()), HashAlgorithmName.SHA256);
        }
        catch (FormatException) { return false; }
        catch (CryptographicException) { return false; }
    }
}
