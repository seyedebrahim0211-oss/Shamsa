package ir.negarkhaneh.phone;

import java.io.ByteArrayOutputStream;
import java.math.BigInteger;
import java.security.GeneralSecurityException;
import java.security.KeyFactory;
import java.security.PublicKey;
import java.security.Signature;
import java.security.spec.X509EncodedKeySpec;
import java.util.Arrays;
import java.util.Base64;

/** Checks the publisher's signature on a release (same key and format as UpdateSignature.cs in the Windows app). */
final class Signed {
    static final String KEY = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEVq6VnomFYQABytfWdRnHR3yI1oRdx2KaUpunoA2oZRqkSn44iGDaoQIn/naKtEoG6zqdbXO8AIw25YrBrkqwSQ==";

    private Signed() { }

    static boolean verify(byte[] data, String signature, String key) {
        try {
            byte[] raw = Base64.getDecoder().decode(signature.trim());
            if (raw.length != 64) return false;
            PublicKey k = KeyFactory.getInstance("EC").generatePublic(new X509EncodedKeySpec(Base64.getDecoder().decode(key)));
            Signature s = Signature.getInstance("SHA256withECDSA");
            s.initVerify(k);
            s.update(data);
            return s.verify(der(raw));
        } catch (GeneralSecurityException | IllegalArgumentException e) {
            return false;
        }
    }

    /** .NET writes an ECDSA signature as r|s; Java wants the same two numbers as DER. */
    static byte[] der(byte[] raw) {
        byte[] r = number(Arrays.copyOfRange(raw, 0, 32)), s = number(Arrays.copyOfRange(raw, 32, 64));
        ByteArrayOutputStream out = new ByteArrayOutputStream();
        out.write(0x30);
        out.write(r.length + s.length);
        out.write(r, 0, r.length);
        out.write(s, 0, s.length);
        return out.toByteArray();
    }

    private static byte[] number(byte[] n) {
        byte[] v = new BigInteger(1, n).toByteArray();
        byte[] out = new byte[v.length + 2];
        out[0] = 2;
        out[1] = (byte) v.length;
        System.arraycopy(v, 0, out, 2, v.length);
        return out;
    }

    /** The hash of one file in SHA256SUMS.txt ("hash *name"), or null. */
    static String sumOf(String sums, String name) {
        for (String line : sums.split("\r?\n")) {
            String[] p = line.trim().split("\\s+\\*?", 2);
            if (p.length == 2 && p[1].equals(name) && p[0].matches("[0-9a-f]{64}")) return p[0];
        }
        return null;
    }

    /** 3.17.2 → 31702, the same number Gradle uses as versionCode; -1 when it is not a version. */
    static long code(String version) {
        String v = version.startsWith("v") ? version.substring(1) : version;
        if (!v.matches("\\d{1,4}\\.\\d{1,2}\\.\\d{1,2}")) return -1;
        String[] p = v.split("\\.");
        return Integer.parseInt(p[0]) * 10000L + Integer.parseInt(p[1]) * 100L + Integer.parseInt(p[2]);
    }
}
