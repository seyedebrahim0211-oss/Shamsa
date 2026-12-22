package ir.negarkhaneh.phone;

import java.io.ByteArrayOutputStream;
import java.io.EOFException;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.net.URLDecoder;
import java.nio.charset.StandardCharsets;
import java.util.HashMap;
import java.util.Locale;
import java.util.Map;

/** The small part of HTTP/1.1 the transfer server needs, with hard limits on everything a stranger can send. */
final class Http {
    static final int MAX_HEAD = 16 * 1024, MAX_JSON = 1024 * 1024;

    private Http() { }

    static final class Request {
        String method = "", path = "";
        final Map<String, String> query = new HashMap<>(), headers = new HashMap<>();
        Body body;

        String text() throws IOException {
            ByteArrayOutputStream out = new ByteArrayOutputStream();
            byte[] b = new byte[8192];
            for (int n; (n = body.read(b, 0, b.length)) > 0; ) {
                if (out.size() + n > MAX_JSON) throw new IOException("body too large");
                out.write(b, 0, n);
            }
            return new String(out.toByteArray(), StandardCharsets.UTF_8);
        }
    }

    /** Request body: exactly Content-Length bytes, or chunked. */
    static final class Body extends InputStream {
        private final InputStream in;
        private final boolean chunked;
        private long left;
        private boolean done, first = true;

        Body(InputStream in, long length, boolean chunked) {
            this.in = in;
            this.chunked = chunked;
            left = chunked ? 0 : length;
            done = !chunked && length == 0;
        }

        boolean finished() { return done; }

        @Override public int read() throws IOException {
            byte[] one = new byte[1];
            return read(one, 0, 1) <= 0 ? -1 : one[0] & 255;
        }

        @Override public int read(byte[] b, int off, int len) throws IOException {
            if (len == 0) return 0;
            if (done) return -1;
            if (chunked && left == 0) {
                if (!first && !line(in, 16).isEmpty()) throw new IOException("bad chunk");
                first = false;
                String size = line(in, 128);
                int semicolon = size.indexOf(';');
                if (semicolon >= 0) size = size.substring(0, semicolon);
                try { left = Long.parseLong(size.trim(), 16); } catch (NumberFormatException e) { throw new IOException("bad chunk"); }
                if (left < 0) throw new IOException("bad chunk");
                if (left == 0) {
                    for (int i = 0; !line(in, 1024).isEmpty(); i++) if (i > 32) throw new IOException("bad trailers");
                    done = true;
                    return -1;
                }
            }
            int n = in.read(b, off, (int) Math.min(len, left));
            if (n < 0) throw new EOFException("connection closed");
            left -= n;
            if (!chunked && left == 0) done = true;
            return n;
        }
    }

    /** Reads one line without its line break. */
    static String line(InputStream in, int max) throws IOException {
        ByteArrayOutputStream out = new ByteArrayOutputStream();
        for (int c; (c = in.read()) != '\n'; ) {
            if (c < 0) throw new EOFException("connection closed");
            if (out.size() >= max) throw new IOException("line too long");
            if (c != '\r') out.write(c);
        }
        return new String(out.toByteArray(), StandardCharsets.ISO_8859_1);
    }

    /** Next request on a kept-alive connection, or null when the other side closed it. */
    static Request read(InputStream in) throws IOException {
        String start;
        try { start = line(in, 8192); } catch (EOFException e) { return null; }
        String[] p = start.split(" ");
        if (p.length != 3 || !p[2].startsWith("HTTP/1.")) throw new IOException("bad request");
        Request r = new Request();
        r.method = p[0];
        int q = p[1].indexOf('?');
        r.path = q < 0 ? p[1] : p[1].substring(0, q);
        if (q >= 0) for (String pair : p[1].substring(q + 1).split("&")) {
            int e = pair.indexOf('=');
            if (e <= 0) continue;
            try { r.query.put(pair.substring(0, e), URLDecoder.decode(pair.substring(e + 1), "UTF-8")); }
            catch (IllegalArgumentException x) { throw new IOException("bad query"); }
        }
        int total = 0;
        for (String h; !(h = line(in, 8192)).isEmpty(); ) {
            total += h.length() + 2;
            if (total > MAX_HEAD) throw new IOException("headers too large");
            int c = h.indexOf(':');
            if (c > 0) r.headers.put(h.substring(0, c).trim().toLowerCase(Locale.ROOT), h.substring(c + 1).trim());
        }
        String coding = r.headers.get("transfer-encoding"), size = r.headers.get("content-length");
        long length = 0;
        if (size != null) {
            try { length = Long.parseLong(size); } catch (NumberFormatException e) { throw new IOException("bad length"); }
            if (length < 0) throw new IOException("bad length");
        }
        r.body = new Body(in, length, coding != null && coding.toLowerCase(Locale.ROOT).contains("chunked"));
        return r;
    }

    static void answer(OutputStream out, int status, String json, boolean close) throws IOException {
        byte[] body = json == null ? new byte[0] : json.getBytes(StandardCharsets.UTF_8);
        String head = "HTTP/1.1 " + status + (status < 300 ? " OK" : " Error") + "\r\n"
                + "Content-Length: " + body.length + "\r\n"
                + (json == null ? "" : "Content-Type: application/json; charset=utf-8\r\n")
                + "Cache-Control: no-store\r\n" + (close ? "Connection: close\r\n" : "") + "\r\n";
        out.write(head.getBytes(StandardCharsets.ISO_8859_1));
        out.write(body);
        out.flush();
    }
}
