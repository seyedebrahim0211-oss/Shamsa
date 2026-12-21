using System.Security.Cryptography;
using System.Text;
using Shamsa.Services;
using Xunit;

namespace Shamsa.Tests;

/// <summary>3.16: signed update manifests, watermark free placement.</summary>
public class Release316Tests
{
    [Fact]
    public void UpdateSignatureAcceptsOnlyTheMatchingKeyAndExactBytes()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string pub = Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
        byte[] sums = Encoding.ASCII.GetBytes("abc123 *Shamsa-Setup-v3.16.0-win-x64.exe\n");
        string sig = Convert.ToBase64String(key.SignData(sums, HashAlgorithmName.SHA256));

        Assert.True(UpdateSignature.Verify(sums, sig, pub));
        // One changed byte (e.g. a swapped installer hash) breaks it.
        var tampered = (byte[])sums.Clone();
        tampered[0] ^= 1;
        Assert.False(UpdateSignature.Verify(tampered, sig, pub));
        // Signed by someone else: refused by the key built into the app.
        Assert.False(UpdateSignature.Verify(sums, sig));
        Assert.False(UpdateSignature.Verify(sums, null, pub));
        Assert.False(UpdateSignature.Verify(sums, "not base64!", pub));
    }

    [Fact]
    public void BuiltInPublicKeyIsAValidP256Key()
    {
        using var key = ECDsa.Create();
        key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(UpdateSignature.PublicKey), out _);
        Assert.Equal(256, key.KeySize);
    }

    [Fact]
    public void WatermarkLegacyPositionsAreUnchanged()
    {
        var wm = new ConverterService.WatermarkSpec(null, "wm.txt", "font.ttf", 3, 80, 16);
        string g = string.Join(" ", ConverterService.BuildWatermarkArguments("a.mp4", "b.mp4", wm, 1920, isVideo: true));
        Assert.Contains("x=w-tw-58:y=h-th-58", g);
        Assert.Contains("fontcolor=0xFFFFFF@0.8", g);
        Assert.Equal(58, ConverterService.WatermarkMargin(1920));
        Assert.Equal(77, ConverterService.WatermarkFontSize(1920, 16, 0));
    }
}
