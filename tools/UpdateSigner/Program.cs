using System.Security.Cryptography;

// Signs SHA256SUMS.txt for in-app updates (ECDSA P-256, SHA-256, IEEE P1363 signature, base64).
//
//   keygen <private-key.pem>          create a key pair; prints the public key to paste into UpdateSignature.PublicKey
//   sign   <private-key.pem> <file>   writes <file>.sig        (the key may also come from env UPDATE_SIGNING_KEY)
//   verify <public-key-base64> <file> checks <file>.sig
//
// Keep the private key OUT of the repository (GitHub secret UPDATE_SIGNING_KEY + an offline backup).
if (args.Length < 1) return Usage();
switch (args[0])
{
    case "keygen" when args.Length == 2:
    {
        if (File.Exists(args[1])) { Console.Error.WriteLine("Refusing to overwrite an existing key: " + args[1]); return 2; }
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(args[1]))!);
        File.WriteAllText(args[1], key.ExportPkcs8PrivateKeyPem());
        Console.WriteLine(Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()));
        return 0;
    }
    case "sign" when args.Length == 3:
    {
        string pem = args[1] == "-" ? Environment.GetEnvironmentVariable("UPDATE_SIGNING_KEY") ?? "" : File.ReadAllText(args[1]);
        if (string.IsNullOrWhiteSpace(pem)) { Console.Error.WriteLine("No signing key."); return 2; }
        using var key = ECDsa.Create();
        key.ImportFromPem(pem);
        byte[] sig = key.SignData(File.ReadAllBytes(args[2]), HashAlgorithmName.SHA256);
        File.WriteAllText(args[2] + ".sig", Convert.ToBase64String(sig));
        Console.WriteLine("Signed " + args[2] + " -> " + args[2] + ".sig  (public key: " + Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()) + ")");
        return 0;
    }
    case "verify" when args.Length == 3:
    {
        using var key = ECDsa.Create();
        key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(args[1]), out _);
        bool ok = key.VerifyData(File.ReadAllBytes(args[2]), Convert.FromBase64String(File.ReadAllText(args[2] + ".sig").Trim()), HashAlgorithmName.SHA256);
        Console.WriteLine(ok ? "OK" : "BAD SIGNATURE");
        return ok ? 0 : 1;
    }
    default:
        return Usage();
}

static int Usage()
{
    Console.Error.WriteLine("usage: UpdateSigner keygen <key.pem> | sign <key.pem|-> <file> | verify <pubkey-b64> <file>");
    return 64;
}
