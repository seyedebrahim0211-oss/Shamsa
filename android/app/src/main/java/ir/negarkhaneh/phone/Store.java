package ir.negarkhaneh.phone;

import android.content.ContentResolver;
import android.content.ContentUris;
import android.content.ContentValues;
import android.database.Cursor;
import android.net.Uri;
import android.os.Environment;
import android.provider.MediaStore;
import android.provider.OpenableColumns;

import java.io.IOException;
import java.io.OutputStream;
import java.util.ArrayList;
import java.util.List;
import java.util.Locale;

/** Reads picked files and saves results in the phone's own Pictures, Movies, Music and Download folders. */
final class Store {
    private static final String FOLDER = "Negarkhaneh";

    private Store() { }

    static final class Info {
        final Uri uri;
        final String name, mime;
        final long size;

        Info(Uri uri, String name, String mime, long size) {
            this.uri = uri;
            this.name = name;
            this.mime = mime;
            this.size = size;
        }

        boolean video() { return mime.startsWith("video/"); }
        boolean image() { return mime.startsWith("image/"); }
    }

    static Info info(Uri uri) {
        ContentResolver r = App.self.getContentResolver();
        String name = null, mime = r.getType(uri);
        long size = -1;
        try (Cursor c = r.query(uri, new String[]{OpenableColumns.DISPLAY_NAME, OpenableColumns.SIZE}, null, null, null)) {
            if (c != null && c.moveToFirst()) {
                name = c.getString(0);
                if (!c.isNull(1)) size = c.getLong(1);
            }
        } catch (RuntimeException e) { /* some providers answer no questions; the defaults below are fine */ }
        if (name == null || name.isEmpty()) name = "file";
        return new Info(uri, name, mime == null ? "application/octet-stream" : mime, size);
    }

    static String mimeOf(String name) {
        String mime = android.webkit.MimeTypeMap.getSingleton().getMimeTypeFromExtension(Cleaner.ext(name));
        return mime == null ? "application/octet-stream" : mime;
    }

    /** Only the last part of a name, without characters that mean something to a file system. */
    static String safeName(String name) {
        String n = name.replace('\\', '/');
        n = n.substring(n.lastIndexOf('/') + 1).replaceAll("[\\p{Cntrl}\\p{Cf}&&[^\\u200c]]", "").replaceAll("[:*?\"<>|]", "_").trim();
        while (n.startsWith(".")) n = n.substring(1);
        if (n.length() > 120) {
            String ext = Cleaner.ext(n);
            n = n.substring(0, 90) + (ext.isEmpty() || ext.length() > 10 ? "" : "." + ext);
        }
        return n.isEmpty() ? "file" : n;
    }

    static String stem(String name) {
        int dot = name.lastIndexOf('.');
        return dot <= 0 ? name : name.substring(0, dot);
    }

    interface Writer { void write(OutputStream out) throws IOException; }

    /** The file becomes visible to other apps only when it is complete; a failed one leaves nothing behind. */
    static Uri save(String name, String mime, Writer writer) throws IOException {
        Uri table;
        String dir;
        if (mime.startsWith("image/")) {
            table = MediaStore.Images.Media.getContentUri(MediaStore.VOLUME_EXTERNAL_PRIMARY);
            dir = Environment.DIRECTORY_PICTURES;
        } else if (mime.startsWith("video/")) {
            table = MediaStore.Video.Media.getContentUri(MediaStore.VOLUME_EXTERNAL_PRIMARY);
            dir = Environment.DIRECTORY_MOVIES;
        } else if (mime.startsWith("audio/")) {
            table = MediaStore.Audio.Media.getContentUri(MediaStore.VOLUME_EXTERNAL_PRIMARY);
            dir = Environment.DIRECTORY_MUSIC;
        } else {
            table = MediaStore.Downloads.getContentUri(MediaStore.VOLUME_EXTERNAL_PRIMARY);
            dir = Environment.DIRECTORY_DOWNLOADS;
        }
        ContentResolver r = App.self.getContentResolver();
        ContentValues v = new ContentValues();
        v.put(MediaStore.MediaColumns.DISPLAY_NAME, name);
        v.put(MediaStore.MediaColumns.MIME_TYPE, mime);
        v.put(MediaStore.MediaColumns.RELATIVE_PATH, dir + "/" + FOLDER);
        v.put(MediaStore.MediaColumns.IS_PENDING, 1);
        Uri uri;
        try {
            uri = r.insert(table, v);
        } catch (IllegalArgumentException | IllegalStateException e) {
            throw new IOException(e);
        }
        if (uri == null) throw new IOException("insert");
        boolean ok = false;
        try {
            try (OutputStream out = r.openOutputStream(uri)) {
                if (out == null) throw new IOException("open");
                writer.write(out);
            }
            ContentValues done = new ContentValues();
            done.put(MediaStore.MediaColumns.IS_PENDING, 0);
            r.update(uri, done, null, null);
            ok = true;
            return uri;
        } finally {
            if (!ok) r.delete(uri, null, null);
        }
    }

    /** Pictures this app saved (from the computer or its own results), newest first. Needs no permission. */
    static List<Uri> pictures(int max) {
        List<Uri> list = new ArrayList<>();
        Uri table = MediaStore.Images.Media.getContentUri(MediaStore.VOLUME_EXTERNAL_PRIMARY);
        try (Cursor c = App.self.getContentResolver().query(table, new String[]{MediaStore.MediaColumns._ID},
                MediaStore.MediaColumns.RELATIVE_PATH + "=?", new String[]{Environment.DIRECTORY_PICTURES + "/" + FOLDER + "/"},
                MediaStore.MediaColumns.DATE_ADDED + " DESC")) {
            while (c != null && c.moveToNext() && list.size() < max) list.add(ContentUris.withAppendedId(table, c.getLong(0)));
        } catch (RuntimeException e) { /* the media database is not ready yet (just after start-up) */ }
        return list;
    }

    static String size(long bytes) {
        if (bytes < 0) return "—";
        String[] units = {"بایت", "کیلوبایت", "مگابایت", "گیگابایت"};
        double v = bytes;
        int u = 0;
        while (v >= 1024 && u < units.length - 1) { v /= 1024; u++; }
        return Ui.fa(String.format(Locale.ROOT, v >= 100 || u == 0 ? "%.0f" : "%.1f", v).replace(".0", "").replace('.', '٫') + " " + units[u]);
    }
}
