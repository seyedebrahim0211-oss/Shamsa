package ir.negarkhaneh.phone;

import static org.junit.Assert.assertEquals;
import static org.junit.Assert.assertFalse;
import static org.junit.Assert.assertNull;
import static org.junit.Assert.assertThrows;
import static org.junit.Assert.assertTrue;

import org.junit.Rule;
import org.junit.Test;
import org.junit.rules.TemporaryFolder;

import java.io.ByteArrayInputStream;
import java.io.File;
import java.io.IOException;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.security.KeyPair;
import java.security.KeyPairGenerator;
import java.security.Signature;
import java.util.Arrays;
import java.util.Base64;
import java.util.List;
import java.util.Map;
import java.util.Random;

/** The parts where a mistake would cost files or safety. */
public class CoreTest {
    @Rule public final TemporaryFolder temp = new TemporaryFolder();
    private static final long NOW = 1_800_000_000_000L;

    private File file(String path, byte[] data, int daysOld) throws IOException {
        File f = new File(temp.getRoot(), path);
        assertTrue(f.getParentFile().isDirectory() || f.getParentFile().mkdirs());
        Files.write(f.toPath(), data);
        assertTrue(f.setLastModified(NOW - daysOld * Cleaner.DAY));
        return f;
    }

    private static byte[] bytes(int size, int seed) {
        byte[] b = new byte[size];
        new Random(seed).nextBytes(b);
        return b;
    }

    private Map<Cleaner.Kind, List<Cleaner.Item>> scan() {
        return new Cleaner(temp.getRoot(), NOW, f -> f.getName().startsWith("installed"), () -> false).scan(s -> { });
    }

    @Test public void duplicatesAlwaysKeepOneCopy() throws IOException {
        byte[] photo = bytes(200_000, 1);
        File camera = file("DCIM/Camera/a.jpg", photo, 5);
        File older = file("Download/a.jpg", photo, 50);
        File copy = file("Pictures/a (1).jpg", photo, 2);
        byte[] almost = photo.clone();
        almost[199_999]++; // same size, same start, different end
        file("Pictures/almost.jpg", almost, 2);
        List<Cleaner.Item> d = scan().get(Cleaner.Kind.DUPLICATE);
        assertEquals(2, d.size());
        for (Cleaner.Item i : d) {
            assertEquals(camera, i.keep);
            assertTrue(i.file.equals(older) || i.file.equals(copy));
            assertTrue(i.stillSafe());
        }
        assertTrue(camera.delete());
        for (Cleaner.Item i : d) assertFalse("the twin is gone, so this one must stay", i.stillSafe());
    }

    @Test public void onlySafeGroupsAreSelected() throws IOException {
        file("Download/movie.crdownload", bytes(100, 2), 3);
        file("Download/fresh.crdownload", bytes(100, 3), 0);
        file("Download/installed.apk", bytes(100, 4), 3);
        file("Download/unknown.apk", bytes(100, 5), 3);
        file("Download/old.pdf", bytes(100, 6), 200);
        file("Pictures/Screenshots/s.png", bytes(100, 7), 60);
        file("DCIM/Camera/family.jpg", bytes(100, 8), 900);
        Map<Cleaner.Kind, List<Cleaner.Item>> r = scan();
        assertEquals(1, r.get(Cleaner.Kind.TEMP).size());
        assertTrue(r.get(Cleaner.Kind.TEMP).get(0).selected);
        for (Cleaner.Item i : r.get(Cleaner.Kind.APK)) assertEquals(i.file.getName().startsWith("installed"), i.selected);
        assertFalse(r.get(Cleaner.Kind.DOWNLOAD).get(0).selected);
        assertFalse(r.get(Cleaner.Kind.SCREENSHOT).get(0).selected);
        for (List<Cleaner.Item> g : r.values()) for (Cleaner.Item i : g) assertFalse(i.file.getPath().contains("Camera"));
    }

    @Test public void emptyFoldersSpareStandardAndAppFolders() throws IOException {
        for (String d : new String[]{"Music", "DCIM/Camera", "OldApp", "Android/data/x", "Android/media/com.app/empty"})
            assertTrue(new File(temp.getRoot(), d).mkdirs());
        List<Cleaner.Item> e = scan().get(Cleaner.Kind.EMPTY);
        assertEquals(1, e.size());
        assertEquals("OldApp", e.get(0).file.getName());
        file("OldApp/new.txt", bytes(5, 9), 0);
        assertFalse(e.get(0).stillSafe());
    }

    @Test public void changedFileIsNotDeleted() throws IOException {
        File f = file("Download/old.pdf", bytes(100, 1), 200);
        Cleaner.Item i = scan().get(Cleaner.Kind.DOWNLOAD).get(0);
        assertTrue(i.stillSafe());
        Files.write(f.toPath(), bytes(120, 2));
        assertFalse(i.stillSafe());
    }

    @Test public void signatureInDotNetFormat() throws Exception {
        KeyPairGenerator g = KeyPairGenerator.getInstance("EC");
        g.initialize(256);
        KeyPair k = g.generateKeyPair();
        String key = Base64.getEncoder().encodeToString(k.getPublic().getEncoded());
        byte[] data = "abc *Negarkhaneh-Android.apk".getBytes(StandardCharsets.UTF_8);
        for (int n = 0; n < 40; n++) { // r and s have different lengths from time to time
            Signature s = Signature.getInstance("SHA256withECDSA");
            s.initSign(k.getPrivate());
            s.update(data);
            String raw = Base64.getEncoder().encodeToString(raw(s.sign()));
            assertTrue(Signed.verify(data, raw, key));
            assertFalse(Signed.verify("abd".getBytes(StandardCharsets.UTF_8), raw, key));
            assertFalse(Signed.verify(data, raw, Signed.KEY));
        }
        assertFalse(Signed.verify(data, "", key));
        assertFalse(Signed.verify(data, "!!", key));
    }

    /** DER → r|s, as .NET writes it. */
    private static byte[] raw(byte[] der) {
        byte[] out = new byte[64];
        int at = 2;
        for (int part = 0; part < 2; part++) {
            int length = der[at + 1];
            byte[] n = Arrays.copyOfRange(der, at + 2, at + 2 + length);
            int skip = Math.max(0, n.length - 32);
            System.arraycopy(n, skip, out, part * 32 + 32 - (n.length - skip), n.length - skip);
            at += 2 + length;
        }
        return out;
    }

    @Test public void versionsAndChecksums() {
        assertEquals(31702, Signed.code("v3.17.2"));
        assertEquals(-1, Signed.code("3.17"));
        assertEquals(-1, Signed.code("v3.17.2-beta"));
        String hash = new String(new char[64]).replace('\0', 'a');
        assertEquals(hash, Signed.sumOf("bad line\r\n" + hash + " *Negarkhaneh-Android.apk\r\n", "Negarkhaneh-Android.apk"));
        assertNull(Signed.sumOf(hash + " *x-Negarkhaneh-Android.apk", "Negarkhaneh-Android.apk"));
    }

    private static Http.Request request(String s) throws IOException {
        return Http.read(new ByteArrayInputStream(s.getBytes(StandardCharsets.ISO_8859_1)));
    }

    @Test public void readsLengthAndChunkedBodies() throws IOException {
        Http.Request a = request("POST /x?a=1&b=%20c HTTP/1.1\r\nContent-Length: 5\r\n\r\nhelloREST");
        assertEquals("POST", a.method);
        assertEquals("/x", a.path);
        assertEquals(" c", a.query.get("b"));
        assertEquals("hello", a.text());
        assertTrue(a.body.finished());
        Http.Request b = request("POST /x HTTP/1.1\r\nTransfer-Encoding: chunked\r\n\r\n4\r\nwiki\r\n5;x=1\r\npedia\r\n0\r\n\r\n");
        assertEquals("wikipedia", b.text());
        assertTrue(b.body.finished());
        assertNull(request(""));
    }

    @Test public void refusesBrokenRequests() {
        assertThrows(IOException.class, () -> request("nonsense\r\n\r\n"));
        assertThrows(IOException.class, () -> request("POST / HTTP/1.1\r\nContent-Length: -4\r\n\r\n"));
        assertThrows(IOException.class, () -> request("GET /" + new String(new char[9000]).replace('\0', 'a') + " HTTP/1.1\r\n\r\n"));
        assertThrows(IOException.class, () -> request("POST / HTTP/1.1\r\nContent-Length: 9\r\n\r\nshort").text());
        assertThrows(IOException.class, () -> request("POST / HTTP/1.1\r\nTransfer-Encoding: chunked\r\n\r\nzz\r\n").text());
    }

    @Test public void videoSizeKeepsShapeAndNeverGrows() {
        assertEquals(720, Imaging.heightFor(1920, 1080, 720));
        assertEquals(1280, Imaging.heightFor(1080, 1920, 720));
        assertEquals(0, Imaging.heightFor(1280, 720, 1080));
        assertEquals(0, Imaging.heightFor(0, 0, 720));
    }
}
