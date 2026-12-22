package ir.negarkhaneh.phone;

import android.app.PendingIntent;
import android.content.BroadcastReceiver;
import android.content.Context;
import android.content.Intent;
import android.content.pm.PackageInfo;
import android.content.pm.PackageInstaller;
import android.net.ConnectivityManager;
import android.os.Build;

import org.json.JSONObject;

import java.io.ByteArrayOutputStream;
import java.io.File;
import java.io.FileInputStream;
import java.io.FileOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.net.URL;
import java.nio.charset.StandardCharsets;
import java.security.GeneralSecurityException;
import java.security.MessageDigest;
import java.util.function.Consumer;

import javax.net.ssl.HttpsURLConnection;

/**
 * Updates come from the same GitHub release as the Windows app and are accepted only when the checksum list carries the
 * publisher's signature. Android then also checks that the new package is signed with this app's own key.
 */
final class Updater {
    static final String REPO = "seyedebrahim0211-oss/Shamsa", APK = "Negarkhaneh-Android.apk";
    private static final long MAX_APK = 100L * 1024 * 1024, HALF_DAY = 12 * 60 * 60 * 1000L;
    private static boolean busy;

    /** Newer version, downloaded and verified, waiting to be installed. */
    static volatile File ready;
    static volatile String readyVersion;

    private Updater() { }

    /** On start: at most twice a day, and only on unmetered networks. */
    static void auto(Runnable changed) {
        App.IO.execute(() -> {
            restore();
            App.ui(changed);
            long since = System.currentTimeMillis() - App.prefs().getLong("updateCheck", 0);
            if (!App.prefs().getBoolean("autoUpdate", true) || since >= 0 && since < HALF_DAY) return;
            ConnectivityManager cm = App.self.getSystemService(ConnectivityManager.class);
            if (cm.getActiveNetwork() == null || cm.isActiveNetworkMetered()) return;
            check(s -> { }, changed);
        });
    }

    /** An update downloaded in an earlier run is still good while it is newer than this app. */
    private static void restore() {
        File f = target();
        if (ready != null || !f.isFile()) return;
        PackageInfo p = App.self.getPackageManager().getPackageArchiveInfo(f.getPath(), 0);
        if (usable(p)) {
            readyVersion = p.versionName;
            ready = f;
        } else f.delete();
    }

    private static boolean usable(PackageInfo p) {
        return p != null && App.self.getPackageName().equals(p.packageName) && p.getLongVersionCode() > BuildConfig.VERSION_CODE;
    }

    private static File target() { return new File(App.self.getNoBackupFilesDir(), "update.apk"); }

    static void check(Consumer<String> status, Runnable changed) {
        synchronized (Updater.class) {
            if (busy) return;
            busy = true;
        }
        App.IO.execute(() -> {
            String message;
            try {
                message = run(status);
            } catch (GeneralSecurityException e) {
                message = "امضای نسخهٔ تازه تأیید نشد؛ برای امنیت نصب نشد.";
            } catch (Exception e) {
                message = "به سرور به‌روزرسانی وصل نشد. اینترنت را بررسی کنید.";
            }
            synchronized (Updater.class) { busy = false; }
            String result = message;
            App.ui(() -> {
                status.accept(result);
                changed.run();
            });
        });
    }

    private static String run(Consumer<String> status) throws Exception {
        App.ui(() -> status.accept("در حال بررسی…"));
        byte[] answer = get("https://api.github.com/repos/" + REPO + "/releases/latest", 4 << 20);
        String tag = new JSONObject(new String(answer, StandardCharsets.UTF_8)).getString("tag_name");
        App.prefs().edit().putLong("updateCheck", System.currentTimeMillis()).apply();
        String latest = "آخرین نسخه را دارید ✓";
        if (!tag.startsWith("v") || Signed.code(tag) <= BuildConfig.VERSION_CODE) return latest;
        if (ready != null && tag.equals("v" + readyVersion)) return Ui.fa("نسخهٔ " + readyVersion + " آمادهٔ نصب است");
        String base = "https://github.com/" + REPO + "/releases/download/" + tag + "/";
        byte[] sums = get(base + "SHA256SUMS.txt", 64 * 1024);
        String signature = new String(get(base + "SHA256SUMS.txt.sig", 1024), StandardCharsets.US_ASCII);
        if (!Signed.verify(sums, signature, Signed.KEY)) throw new GeneralSecurityException("signature");
        String expected = Signed.sumOf(new String(sums, StandardCharsets.UTF_8), APK);
        if (expected == null) return latest; // this release has no phone app

        File part = new File(App.self.getNoBackupFilesDir(), "update.part");
        MessageDigest md = MessageDigest.getInstance("SHA-256");
        HttpsURLConnection c = open(base + APK);
        try (InputStream in = c.getInputStream(); OutputStream out = new FileOutputStream(part)) {
            long total = c.getContentLengthLong(), done = 0;
            int shown = -1;
            byte[] b = new byte[64 * 1024];
            for (int n; (n = in.read(b)) > 0; ) {
                done += n;
                if (done > MAX_APK) throw new IOException("too large");
                md.update(b, 0, n);
                out.write(b, 0, n);
                int percent = total > 0 ? (int) (done * 100 / total) : 0;
                if (percent != shown) {
                    shown = percent;
                    App.ui(() -> status.accept(Ui.fa("دانلود نسخهٔ تازه: " + percent + "٪")));
                }
            }
        } finally {
            c.disconnect();
        }
        PackageInfo p = Cleaner.hex(md.digest()).equals(expected) ? App.self.getPackageManager().getPackageArchiveInfo(part.getPath(), 0) : null;
        if (!usable(p)) {
            part.delete();
            throw new GeneralSecurityException("package");
        }
        if (!part.renameTo(target())) throw new IOException("rename");
        readyVersion = p.versionName;
        ready = target();
        return Ui.fa("نسخهٔ " + readyVersion + " آمادهٔ نصب است");
    }

    private static HttpsURLConnection open(String url) throws IOException {
        HttpsURLConnection c = (HttpsURLConnection) new URL(url).openConnection();
        c.setConnectTimeout(15000);
        c.setReadTimeout(30000);
        c.setRequestProperty("User-Agent", "Negarkhaneh-Android");
        int code = c.getResponseCode();
        if (code != 200) {
            c.disconnect();
            throw new IOException("HTTP " + code);
        }
        return c;
    }

    private static byte[] get(String url, int max) throws IOException {
        HttpsURLConnection c = open(url);
        try (InputStream in = c.getInputStream()) {
            ByteArrayOutputStream out = new ByteArrayOutputStream();
            byte[] b = new byte[8192];
            for (int n; (n = in.read(b)) > 0; ) {
                if (out.size() + n > max) throw new IOException("too large");
                out.write(b, 0, n);
            }
            return out.toByteArray();
        } finally {
            c.disconnect();
        }
    }

    /** Hands the verified file to Android's installer. Call from a background thread. */
    static void install(Context context) throws IOException {
        File f = ready;
        if (f == null) return;
        PackageInstaller installer = context.getPackageManager().getPackageInstaller();
        PackageInstaller.SessionParams params = new PackageInstaller.SessionParams(PackageInstaller.SessionParams.MODE_FULL_INSTALL);
        params.setAppPackageName(context.getPackageName());
        params.setSize(f.length());
        if (Build.VERSION.SDK_INT >= 31) params.setRequireUserAction(PackageInstaller.SessionParams.USER_ACTION_NOT_REQUIRED);
        int id = installer.createSession(params);
        try (PackageInstaller.Session session = installer.openSession(id)) {
            try (InputStream in = new FileInputStream(f); OutputStream out = session.openWrite("app", 0, f.length())) {
                byte[] b = new byte[64 * 1024];
                for (int n; (n = in.read(b)) > 0; ) out.write(b, 0, n);
                session.fsync(out);
            }
            int flags = PendingIntent.FLAG_UPDATE_CURRENT | (Build.VERSION.SDK_INT >= 31 ? PendingIntent.FLAG_MUTABLE : 0);
            session.commit(PendingIntent.getBroadcast(context, id, new Intent(context, InstallResult.class), flags).getIntentSender());
        }
    }

    /** Not exported: only the system installer, through our own PendingIntent, can reach it. */
    public static final class InstallResult extends BroadcastReceiver {
        @SuppressWarnings("deprecation")
        @Override public void onReceive(Context context, Intent intent) {
            int status = intent.getIntExtra(PackageInstaller.EXTRA_STATUS, PackageInstaller.STATUS_FAILURE);
            if (status == PackageInstaller.STATUS_PENDING_USER_ACTION) {
                Intent confirm = intent.getParcelableExtra(Intent.EXTRA_INTENT);
                if (confirm != null) context.startActivity(confirm.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK));
            } else if (status != PackageInstaller.STATUS_SUCCESS && status != PackageInstaller.STATUS_FAILURE_ABORTED)
                Ui.toast("نصب نسخهٔ تازه انجام نشد");
        }
    }
}
