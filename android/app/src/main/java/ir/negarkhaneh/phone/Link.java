package ir.negarkhaneh.phone;

import android.content.Context;
import android.net.ConnectivityManager;
import android.net.Network;
import android.net.NetworkCapabilities;
import android.net.Uri;
import android.net.wifi.WifiManager;
import android.os.Build;
import android.security.keystore.KeyGenParameterSpec;
import android.security.keystore.KeyProperties;
import android.util.Log;

import org.json.JSONException;
import org.json.JSONObject;

import java.io.BufferedInputStream;
import java.io.BufferedOutputStream;
import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.math.BigInteger;
import java.net.DatagramPacket;
import java.net.Inet4Address;
import java.net.InetAddress;
import java.net.InetSocketAddress;
import java.net.InterfaceAddress;
import java.net.MulticastSocket;
import java.net.NetworkInterface;
import java.net.Proxy;
import java.net.URL;
import java.nio.charset.StandardCharsets;
import java.security.GeneralSecurityException;
import java.security.KeyPairGenerator;
import java.security.KeyStore;
import java.security.MessageDigest;
import java.security.SecureRandom;
import java.security.cert.Certificate;
import java.security.cert.X509Certificate;
import java.util.ArrayList;
import java.util.Collections;
import java.util.Date;
import java.util.Iterator;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.concurrent.ConcurrentHashMap;
import java.util.concurrent.CountDownLatch;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.TimeUnit;
import java.util.concurrent.atomic.AtomicInteger;
import java.util.function.Consumer;

import javax.net.ssl.HttpsURLConnection;
import javax.net.ssl.KeyManagerFactory;
import javax.net.ssl.SSLContext;
import javax.net.ssl.SSLPeerUnverifiedException;
import javax.net.ssl.SSLServerSocket;
import javax.net.ssl.SSLSession;
import javax.net.ssl.SSLSocket;
import javax.net.ssl.TrustManager;
import javax.security.auth.x500.X500Principal;

/**
 * The link with Negarkhaneh on Windows: LocalSend protocol v2 over HTTPS on the local network, in both directions.
 * Certificates are self-signed, so identity is the certificate's SHA-256 fingerprint: a computer the user has trusted is
 * recognised by the certificate it proves to own, never by the name it claims. Runs only while the app is on screen.
 */
final class Link {
    static final int PORT = 53317;
    private static final String TAG = "Link", GROUP = "224.0.0.167", API = "/api/localsend/v2/";
    private static final int MAX_FILES = 500, MAX_PEERS = 32;

    static final class Peer {
        final String fingerprint, alias, host;
        final int port;
        final boolean computer;

        Peer(String fingerprint, String alias, String host, int port, boolean computer) {
            this.fingerprint = fingerprint;
            this.alias = alias;
            this.host = host;
            this.port = port;
            this.computer = computer;
        }

        /** Short code shown on both devices, so the user can see it is really the same computer. */
        String code() { return codeOf(fingerprint); }
    }

    static String codeOf(String fingerprint) {
        String f = fingerprint.toUpperCase(java.util.Locale.ROOT);
        return f.length() < 8 ? f : f.substring(0, 4) + "-" + f.substring(4, 8);
    }

    interface Listener {
        void peersChanged();
        /** Runs on the main thread. answer: 0 = no, 1 = accept, 2 = accept and trust this computer (only when verified). */
        void ask(String alias, String code, boolean verified, int files, long bytes, Consumer<Integer> answer);
        void progress(String text, int percent);
        void received(List<Uri> files, String alias);
    }

    private static final class Incoming {
        final String id = token(), alias, host;
        final Map<String, JSONObject> files = new LinkedHashMap<>();
        final Map<String, String> tokens = new ConcurrentHashMap<>();
        final List<Uri> saved = Collections.synchronizedList(new ArrayList<>());
        long total, done;
        volatile long activity = System.currentTimeMillis();
        volatile boolean cancelled;

        Incoming(String alias, String host) { this.alias = alias; this.host = host; }
    }

    private static Link current;

    final Map<String, Peer> peers = new ConcurrentHashMap<>();
    private final Listener listener;
    private final ExecutorService pool = Executors.newCachedThreadPool();
    private volatile boolean running = true;
    private volatile SSLServerSocket server;
    private volatile MulticastSocket multicast;
    private WifiManager.MulticastLock lock;
    private static SSLContext ssl;
    private static String fingerprint;
    private Incoming incoming;

    static synchronized Link start(Listener listener) {
        if (current == null) {
            current = new Link(listener);
            current.pool.execute(current::run);
        }
        return current;
    }

    static synchronized Link get() { return current; }

    static synchronized void stop() {
        if (current != null) current.close();
        current = null;
    }

    private Link(Listener listener) { this.listener = listener; }

    private void close() {
        running = false;
        try { if (server != null) server.close(); } catch (IOException e) { /* closing anyway */ }
        MulticastSocket m = multicast;
        if (m != null) App.IO.execute(m::close);
        if (lock != null && lock.isHeld()) lock.release();
        pool.shutdownNow();
    }

    /** True while files are on their way in; the app then keeps the link open. */
    synchronized boolean receiving() {
        return incoming != null && System.currentTimeMillis() - incoming.activity < 60_000;
    }

    // ------------------------------------------------------------------ identity

    private static String token() {
        byte[] b = new byte[16];
        new SecureRandom().nextBytes(b);
        return Cleaner.hex(b);
    }

    private static String fingerprintOf(Certificate c) throws GeneralSecurityException {
        return Cleaner.hex(MessageDigest.getInstance("SHA-256").digest(c.getEncoded()));
    }

    /** The private key is made in the phone's secure key store and can never leave it. */
    private static synchronized void identity() throws GeneralSecurityException, IOException {
        if (ssl != null) return;
        KeyStore ks = KeyStore.getInstance("AndroidKeyStore");
        ks.load(null);
        if (!ks.containsAlias("link")) {
            KeyPairGenerator g = KeyPairGenerator.getInstance(KeyProperties.KEY_ALGORITHM_EC, "AndroidKeyStore");
            g.initialize(new KeyGenParameterSpec.Builder("link", KeyProperties.PURPOSE_SIGN | KeyProperties.PURPOSE_VERIFY)
                    .setAlgorithmParameterSpec(new java.security.spec.ECGenParameterSpec("secp256r1"))
                    .setDigests(KeyProperties.DIGEST_NONE, KeyProperties.DIGEST_SHA256, KeyProperties.DIGEST_SHA384, KeyProperties.DIGEST_SHA512)
                    .setCertificateSubject(new X500Principal("CN=Negarkhaneh Phone"))
                    .setCertificateSerialNumber(new BigInteger(64, new SecureRandom()))
                    .setCertificateNotBefore(new Date(System.currentTimeMillis() - Cleaner.DAY))
                    .setCertificateNotAfter(new Date(System.currentTimeMillis() + 3650 * Cleaner.DAY))
                    .build());
            g.generateKeyPair();
        }
        fingerprint = fingerprintOf(ks.getCertificate("link"));
        KeyManagerFactory kmf = KeyManagerFactory.getInstance(KeyManagerFactory.getDefaultAlgorithm());
        kmf.init(ks, null);
        SSLContext c = SSLContext.getInstance("TLS");
        c.init(kmf.getKeyManagers(), new TrustManager[]{new AnyCertificate()}, null);
        ssl = c;
    }

    /** Accepts any certificate here because every caller compares its fingerprint afterwards (see {@link #open} and {@link #serve}). */
    private static final class AnyCertificate extends javax.net.ssl.X509ExtendedTrustManager {
        @Override public void checkClientTrusted(X509Certificate[] c, String a) { }
        @Override public void checkServerTrusted(X509Certificate[] c, String a) { }
        @Override public void checkClientTrusted(X509Certificate[] c, String a, java.net.Socket s) { }
        @Override public void checkServerTrusted(X509Certificate[] c, String a, java.net.Socket s) { }
        @Override public void checkClientTrusted(X509Certificate[] c, String a, javax.net.ssl.SSLEngine e) { }
        @Override public void checkServerTrusted(X509Certificate[] c, String a, javax.net.ssl.SSLEngine e) { }
        @Override public X509Certificate[] getAcceptedIssuers() { return new X509Certificate[0]; }
    }

    static String trustedComputer() { return App.prefs().getString("computer", ""); }
    static String trustedName() { return App.prefs().getString("computerName", ""); }

    static void trust(String fingerprint, String alias) {
        App.prefs().edit().putString("computer", fingerprint).putString("computerName", alias).apply();
    }

    static void forget() { App.prefs().edit().remove("computer").remove("computerName").apply(); }

    /** The trusted computer when it is on the network now, or null. */
    Peer computer() {
        String t = trustedComputer();
        return t.isEmpty() ? null : peers.get(t);
    }

    private JSONObject me(Boolean announce) throws JSONException {
        SSLServerSocket s = server;
        JSONObject o = new JSONObject().put("alias", Build.MODEL).put("version", "2.0").put("deviceModel", "Negarkhaneh Android")
                .put("deviceType", "mobile").put("fingerprint", fingerprint).put("port", s == null ? PORT : s.getLocalPort())
                .put("protocol", "https").put("download", false);
        if (announce != null) o.put("announce", announce);
        return o;
    }

    // ------------------------------------------------------------------ server

    private void run() {
        try {
            identity();
            SSLServerSocket s = (SSLServerSocket) ssl.getServerSocketFactory().createServerSocket();
            s.setReuseAddress(true);
            try {
                s.bind(new InetSocketAddress(PORT), 16);
            } catch (IOException busy) { // the LocalSend app may be running: use a free port and announce that one
                s.close();
                s = (SSLServerSocket) ssl.getServerSocketFactory().createServerSocket(0);
            }
            s.setWantClientAuth(true);
            server = s;
            if (!running) { s.close(); return; }
            pool.execute(this::listen);
            AtomicInteger open = new AtomicInteger();
            while (running) {
                SSLSocket socket = (SSLSocket) s.accept();
                if (open.get() >= 16 || !local(socket.getInetAddress())) { socket.close(); continue; }
                open.incrementAndGet();
                pool.execute(() -> {
                    try { serve(socket); } finally { open.decrementAndGet(); }
                });
            }
        } catch (IOException | GeneralSecurityException | RuntimeException e) {
            if (running) Log.w(TAG, "server stopped", e);
        }
    }

    static boolean local(InetAddress a) { return a instanceof Inet4Address && (a.isSiteLocalAddress() || a.isLinkLocalAddress()); }

    private void serve(SSLSocket socket) {
        try (SSLSocket s = socket) {
            s.setSoTimeout(30_000);
            s.startHandshake();
            String verified = null; // the fingerprint the other side has proven, not just claimed
            try { verified = fingerprintOf(s.getSession().getPeerCertificates()[0]); } catch (SSLPeerUnverifiedException e) { /* sent none */ }
            InputStream in = new BufferedInputStream(s.getInputStream(), 1 << 16);
            OutputStream out = new BufferedOutputStream(s.getOutputStream());
            for (Http.Request r; running && (r = Http.read(in)) != null; ) {
                int status = 500;
                String json = null;
                try {
                    Object[] a = handle(r, s.getInetAddress().getHostAddress(), verified);
                    status = (Integer) a[0];
                    json = (String) a[1];
                } catch (JSONException e) {
                    status = 400;
                }
                boolean close = !r.body.finished();
                Http.answer(out, status, json, close);
                if (close) break;
            }
        } catch (IOException | GeneralSecurityException | RuntimeException e) {
            Log.i(TAG, "connection ended: " + e.getMessage());
        }
    }

    private static Object[] reply(int status) { return new Object[]{status, null}; }

    private Object[] handle(Http.Request r, String host, String verified) throws IOException, JSONException {
        if (!r.path.startsWith(API)) return reply(404);
        switch (r.method + " " + r.path.substring(API.length())) {
            case "GET info":
                return new Object[]{200, me(null).toString()};
            case "POST register":
                add(new JSONObject(r.text()), host);
                return new Object[]{200, me(null).toString()};
            case "POST prepare-upload":
                return prepare(new JSONObject(r.text()), host, verified);
            case "POST upload":
                return reply(upload(r, host));
            case "POST cancel":
                synchronized (this) {
                    if (incoming != null && incoming.host.equals(host) && incoming.id.equals(r.query.get("sessionId"))) {
                        incoming.cancelled = true;
                        finish();
                    }
                }
                return reply(200);
            default:
                return reply(404);
        }
    }

    private Object[] prepare(JSONObject body, String host, String verified) throws JSONException {
        JSONObject info = body.getJSONObject("info"), files = body.getJSONObject("files");
        if (files.length() == 0 || files.length() > MAX_FILES) return reply(400);
        String alias = clip(info.optString("alias", "رایانه"));
        Incoming s = new Incoming(alias, host);
        for (Iterator<String> it = files.keys(); it.hasNext(); ) {
            String id = it.next();
            JSONObject f = files.getJSONObject(id);
            long size = f.optLong("size", -1);
            if (size < 0) return reply(400);
            s.total += size;
            s.files.put(id, f);
            s.tokens.put(id, token());
        }
        if (s.total < 0 || s.total > App.self.getCacheDir().getUsableSpace() - (200L << 20)) return reply(507);
        synchronized (this) {
            if (receiving()) return reply(409);
            incoming = s;
        }
        // Only the certificate proves who is asking; a trusted computer needs no question.
        if (verified == null || !verified.equals(trustedComputer())) {
            CountDownLatch wait = new CountDownLatch(1);
            AtomicInteger answer = new AtomicInteger();
            App.ui(() -> listener.ask(alias, verified == null ? "" : codeOf(verified), verified != null, s.files.size(), s.total, a -> {
                answer.set(a);
                wait.countDown();
            }));
            try {
                if (!wait.await(55, TimeUnit.SECONDS)) answer.set(0);
            } catch (InterruptedException e) {
                answer.set(0);
            }
            if (answer.get() == 0 || s.cancelled) {
                synchronized (this) { if (incoming == s) incoming = null; }
                return reply(403);
            }
            if (answer.get() == 2 && verified != null) trust(verified, alias);
        }
        s.activity = System.currentTimeMillis();
        JSONObject tokens = new JSONObject();
        for (Map.Entry<String, String> t : s.tokens.entrySet()) tokens.put(t.getKey(), t.getValue());
        return new Object[]{200, new JSONObject().put("sessionId", s.id).put("files", tokens).toString()};
    }

    private int upload(Http.Request r, String host) throws IOException {
        Incoming s;
        String id = r.query.get("fileId"), given = r.query.get("token");
        synchronized (this) {
            s = incoming;
            if (s == null || id == null || given == null || !s.host.equals(host) || !s.id.equals(r.query.get("sessionId"))) return 403;
            String expected = s.tokens.get(id);
            if (expected == null || !MessageDigest.isEqual(expected.getBytes(StandardCharsets.UTF_8), given.getBytes(StandardCharsets.UTF_8))) return 403;
            s.tokens.remove(id); // each file may come once
        }
        JSONObject f = s.files.get(id);
        String name = Store.safeName(f.optString("fileName", "file"));
        long size = f.optLong("size");
        try {
            Uri uri = Store.save(name, Store.mimeOf(name), out -> {
                byte[] b = new byte[1 << 16];
                long done = 0;
                int shown = -1;
                for (int n; (n = r.body.read(b, 0, b.length)) > 0; ) {
                    if (s.cancelled || !running) throw new IOException("cancelled");
                    done += n;
                    if (done > size) throw new IOException("longer than announced");
                    out.write(b, 0, n);
                    s.activity = System.currentTimeMillis();
                    synchronized (s) { s.done += n; }
                    int percent = s.total == 0 ? 100 : (int) (s.done * 100 / s.total);
                    if (percent != shown) {
                        shown = percent;
                        App.ui(() -> listener.progress("دریافت از " + s.alias, percent));
                    }
                }
                if (done != size) throw new IOException("incomplete");
            });
            s.saved.add(uri);
            return 200;
        } catch (IOException e) {
            Log.w(TAG, "receive failed", e);
            return s.cancelled ? 409 : 500;
        } finally {
            synchronized (this) { if (s.tokens.isEmpty() && incoming == s) finish(); }
        }
    }

    /** Ends the running transfer; call while holding the lock. */
    private void finish() {
        Incoming s = incoming;
        incoming = null;
        List<Uri> saved = new ArrayList<>(s.saved);
        // The last file is added just before this runs.
        App.ui(() -> listener.received(saved, s.alias));
    }

    // ------------------------------------------------------------------ discovery

    private static String clip(String alias) {
        String a = alias.replaceAll("[\\p{Cntrl}]", " ").trim();
        return a.isEmpty() ? "رایانه" : a.substring(0, Math.min(40, a.length()));
    }

    private void add(JSONObject o, String host) {
        String f = o.optString("fingerprint");
        int port = o.optInt("port", PORT);
        if (f.length() != 64 || f.equals(fingerprint) || port < 1 || port > 65535 || !"https".equals(o.optString("protocol", "https"))) return;
        if (peers.size() >= MAX_PEERS && !peers.containsKey(f)) return;
        peers.put(f, new Peer(f, clip(o.optString("alias")), host, port, !"mobile".equals(o.optString("deviceType"))));
        App.ui(listener::peersChanged);
    }

    private static List<InterfaceAddress> addresses() {
        List<InterfaceAddress> list = new ArrayList<>();
        try {
            for (NetworkInterface n : Collections.list(NetworkInterface.getNetworkInterfaces())) {
                if (!n.isUp() || n.isLoopback() || n.isPointToPoint()) continue;
                for (InterfaceAddress a : n.getInterfaceAddresses())
                    if (a.getAddress() instanceof Inet4Address && a.getAddress().isSiteLocalAddress()) list.add(a);
            }
        } catch (IOException e) { /* no network */ }
        return list;
    }

    static boolean online() { return !addresses().isEmpty(); }

    private void listen() {
        WifiManager wifi = App.self.getSystemService(WifiManager.class);
        if (wifi != null) {
            lock = wifi.createMulticastLock("negarkhaneh");
            lock.setReferenceCounted(false);
            lock.acquire();
        }
        try (MulticastSocket m = new MulticastSocket(PORT)) {
            multicast = m;
            InetAddress group = InetAddress.getByName(GROUP);
            for (InterfaceAddress a : addresses())
                try { m.joinGroup(new InetSocketAddress(group, PORT), NetworkInterface.getByInetAddress(a.getAddress())); } catch (IOException e) { /* next one */ }
            pool.execute(this::announce);
            byte[] b = new byte[8192];
            while (running) {
                DatagramPacket p = new DatagramPacket(b, b.length);
                m.receive(p);
                if (!local(p.getAddress())) continue;
                try {
                    JSONObject o = new JSONObject(new String(p.getData(), 0, p.getLength(), StandardCharsets.UTF_8));
                    String host = p.getAddress().getHostAddress();
                    add(o, host);
                    if (o.optBoolean("announce") && !fingerprint.equals(o.optString("fingerprint"))) {
                        int port = o.optInt("port", PORT);
                        pool.execute(() -> register(host, port, 3000));
                    }
                } catch (JSONException e) { /* not ours */ }
            }
        } catch (IOException | RuntimeException e) {
            if (running) Log.w(TAG, "discovery stopped", e);
        }
    }

    private void announce() {
        MulticastSocket m = multicast;
        try {
            byte[] b = me(true).toString().getBytes(StandardCharsets.UTF_8);
            for (int wait : new int[]{0, 500, 2000}) {
                Thread.sleep(wait);
                for (InterfaceAddress a : addresses())
                    try {
                        m.setNetworkInterface(NetworkInterface.getByInetAddress(a.getAddress()));
                        m.send(new DatagramPacket(b, b.length, InetAddress.getByName(GROUP), PORT));
                    } catch (IOException e) { /* next interface */ }
            }
        } catch (InterruptedException | JSONException e) { /* stopping */ }
    }

    /** Looks for computers: a multicast call, then asking every address of the local network, for routers that block multicast. */
    void search(Runnable finished) {
        pool.execute(() -> {
            if (multicast != null) announce();
            if (peers.isEmpty()) {
                ExecutorService scan = Executors.newFixedThreadPool(40);
                for (InterfaceAddress a : addresses()) {
                    byte[] ip = a.getAddress().getAddress();
                    int own = ip[3] & 255;
                    for (int i = 1; i < 255; i++) {
                        if (i == own) continue;
                        String host = (ip[0] & 255) + "." + (ip[1] & 255) + "." + (ip[2] & 255) + "." + i;
                        scan.execute(() -> { if (running) register(host, PORT, 900); });
                    }
                }
                scan.shutdown();
                try { scan.awaitTermination(20, TimeUnit.SECONDS); } catch (InterruptedException e) { scan.shutdownNow(); }
            }
            App.ui(finished);
        });
    }

    private void register(String host, int port, int timeout) {
        String[] seen = new String[1];
        try {
            HttpsURLConnection c = open(host, port, "register", null, seen, timeout);
            try {
                write(c, me(null).toString());
                if (c.getResponseCode() != 200) return;
                JSONObject o = new JSONObject(text(c)).put("port", port).put("protocol", "https");
                // The answer must come from the owner of the fingerprint it names.
                if (seen[0] != null && seen[0].equals(o.optString("fingerprint"))) add(o, host);
            } finally {
                c.disconnect();
            }
        } catch (IOException | JSONException | RuntimeException e) { /* nobody there */ }
    }

    // ------------------------------------------------------------------ client

    /** The Wi-Fi network itself, so a VPN on the phone does not swallow local traffic. */
    private static Network wifi() {
        ConnectivityManager cm = App.self.getSystemService(ConnectivityManager.class);
        for (Network n : cm.getAllNetworks()) {
            NetworkCapabilities c = cm.getNetworkCapabilities(n);
            if (c != null && c.hasTransport(NetworkCapabilities.TRANSPORT_WIFI) && !c.hasTransport(NetworkCapabilities.TRANSPORT_VPN)) return n;
        }
        return null;
    }

    /** With {@code pinned}, only the device that owns this certificate fingerprint is accepted. */
    private static HttpsURLConnection open(String host, int port, String path, String pinned, String[] seen, int timeout) throws IOException {
        URL url = new URL("https", host, port, API + path);
        Network wifi = wifi();
        HttpsURLConnection c = (HttpsURLConnection) (wifi != null ? wifi.openConnection(url, Proxy.NO_PROXY) : url.openConnection(Proxy.NO_PROXY));
        c.setSSLSocketFactory(ssl.getSocketFactory());
        c.setHostnameVerifier((h, session) -> {
            String actual = peer(session);
            if (seen != null) seen[0] = actual;
            return actual != null && (pinned == null || pinned.equalsIgnoreCase(actual));
        });
        c.setInstanceFollowRedirects(false);
        c.setConnectTimeout(timeout);
        c.setReadTimeout(Math.max(timeout, 3000));
        c.setRequestMethod("POST");
        c.setDoOutput(true);
        return c;
    }

    private static String peer(SSLSession s) {
        try { return fingerprintOf(s.getPeerCertificates()[0]); } catch (SSLPeerUnverifiedException | GeneralSecurityException e) { return null; }
    }

    private static void write(HttpsURLConnection c, String json) throws IOException {
        byte[] b = json.getBytes(StandardCharsets.UTF_8);
        c.setRequestProperty("Content-Type", "application/json");
        c.setFixedLengthStreamingMode(b.length);
        try (OutputStream out = c.getOutputStream()) { out.write(b); }
    }

    private static String text(HttpsURLConnection c) throws IOException {
        try (InputStream in = c.getInputStream()) {
            ByteArrayOutputStream out = new ByteArrayOutputStream();
            byte[] b = new byte[8192];
            for (int n; (n = in.read(b)) > 0; ) {
                if (out.size() + n > Http.MAX_JSON) throw new IOException("answer too large");
                out.write(b, 0, n);
            }
            return new String(out.toByteArray(), StandardCharsets.UTF_8);
        }
    }

    /** Sends files to a computer; {@code done} gets null on success or a message the user can act on. */
    void send(Peer to, List<Uri> uris, Consumer<String> done) {
        App.IO.execute(() -> {
            String error;
            try {
                error = sendAll(to, uris);
            } catch (javax.net.ssl.SSLException e) {
                error = "اتصال امن برقرار نشد یا این همان رایانهٔ قبلی نیست. چیزی ارسال نشد.";
            } catch (java.io.FileNotFoundException | SecurityException e) {
                error = "یکی از فایل‌ها دیگر در دسترس نیست؛ دوباره انتخابش کنید.";
            } catch (IOException | JSONException | RuntimeException e) {
                Log.w(TAG, "send failed", e);
                error = "ارتباط با رایانه قطع شد. «انتقال نزدیک» را در نگارخانهٔ ویندوز باز نگه دارید و دوباره بزنید.";
            }
            String result = error;
            App.ui(() -> done.accept(result));
        });
    }

    private String sendAll(Peer to, List<Uri> uris) throws IOException, JSONException {
        JSONObject files = new JSONObject();
        List<Store.Info> infos = new ArrayList<>();
        long total = 0;
        for (Uri u : uris) {
            Store.Info i = Store.info(u);
            if (i.size < 0) { // the provider does not know the size: count it
                long n = 0;
                try (InputStream in = App.self.getContentResolver().openInputStream(u)) {
                    byte[] b = new byte[1 << 16];
                    for (int x; (x = in.read(b)) > 0; ) n += x;
                }
                i = new Store.Info(u, i.name, i.mime, n);
            }
            String id = "f" + infos.size();
            files.put(id, new JSONObject().put("id", id).put("fileName", Store.safeName(i.name)).put("size", i.size).put("fileType", i.mime));
            infos.add(i);
            total += i.size;
        }
        App.ui(() -> listener.progress("منتظر تأیید روی " + to.alias, 0));
        HttpsURLConnection c = open(to.host, to.port, "prepare-upload", to.fingerprint, null, 8000);
        JSONObject answer;
        try {
            c.setReadTimeout(120_000); // someone has to press "accept" on the computer
            write(c, new JSONObject().put("info", me(null)).put("files", files).toString());
            int status = c.getResponseCode();
            if (status == 204) return null;
            if (status == 401) return "در نگارخانهٔ ویندوز برای دریافت، رمز گذاشته شده است. برای ارسال از گوشی آن را بردارید.";
            if (status == 403) return "درخواست روی رایانه رد شد.";
            if (status == 409) return "رایانه مشغول انتقال دیگری است؛ کمی بعد دوباره بزنید.";
            if (status != 200) return Ui.fa("رایانه خطا داد (" + status + ").");
            answer = new JSONObject(text(c));
        } finally {
            c.disconnect();
        }
        JSONObject tokens = answer.getJSONObject("files");
        long sent = 0;
        for (int i = 0; i < infos.size(); i++) {
            Store.Info f = infos.get(i);
            String id = "f" + i, token = tokens.optString(id);
            if (token.isEmpty()) { sent += f.size; continue; } // the computer did not want this one
            HttpsURLConnection u = open(to.host, to.port, "upload?sessionId=" + Uri.encode(answer.getString("sessionId")) + "&fileId=" + id
                    + "&token=" + Uri.encode(token), to.fingerprint, null, 8000);
            try (InputStream in = App.self.getContentResolver().openInputStream(f.uri)) {
                if (in == null) throw new java.io.FileNotFoundException();
                u.setReadTimeout(60_000);
                u.setRequestProperty("Content-Type", f.mime);
                u.setFixedLengthStreamingMode(f.size);
                try (OutputStream out = u.getOutputStream()) {
                    byte[] b = new byte[1 << 16];
                    int shown = -1;
                    for (int n; (n = in.read(b)) > 0; ) {
                        out.write(b, 0, n);
                        sent += n;
                        int percent = total == 0 ? 100 : (int) (sent * 100 / total);
                        if (percent != shown) {
                            shown = percent;
                            App.ui(() -> listener.progress("ارسال به " + to.alias, percent));
                        }
                    }
                }
                if (u.getResponseCode() != 200) return "رایانه یکی از فایل‌ها را نپذیرفت.";
            } finally {
                u.disconnect();
            }
        }
        return null;
    }
}
