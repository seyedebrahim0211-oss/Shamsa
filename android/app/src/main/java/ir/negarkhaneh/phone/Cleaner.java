package ir.negarkhaneh.phone;

import java.io.File;
import java.io.FileInputStream;
import java.io.IOException;
import java.io.InputStream;
import java.security.MessageDigest;
import java.security.NoSuchAlgorithmException;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.Collections;
import java.util.Comparator;
import java.util.HashMap;
import java.util.HashSet;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.Set;
import java.util.function.BooleanSupplier;
import java.util.function.Consumer;
import java.util.function.Predicate;

/** Finds files that are probably not needed. It only lists them; nothing here deletes anything. */
final class Cleaner {
    static final long DAY = 24L * 60 * 60 * 1000;

    enum Kind {
        TEMP("فایل‌های موقت و ناقص", "دانلودهای نیمه‌کاره، گزارش‌ها و پیش‌نمایش‌های قدیمی"),
        APK("فایل‌های نصب (APK)", "فایل نصب برنامه‌هایی که نصب شده‌اند انتخاب شده؛ خود برنامه پاک نمی‌شود"),
        DUPLICATE("فایل‌های تکراری", "محتوایشان کاملاً یکی است؛ همیشه یک نسخه می‌ماند"),
        EMPTY("پوشه‌های خالی", "پوشه‌هایی که هیچ فایلی ندارند"),
        SCREENSHOT("اسکرین‌شات‌های قدیمی", "بیشتر از ۳۰ روز از آن‌ها گذشته"),
        BIG("فایل‌های خیلی بزرگ", "بزرگ‌تر از ۱۰۰ مگابایت"),
        DOWNLOAD("دانلودهای قدیمی", "بیشتر از ۹۰ روز از آن‌ها گذشته");

        final String title, hint;

        Kind(String title, String hint) { this.title = title; this.hint = hint; }
    }

    static final class Item {
        final Kind kind;
        final File file;
        final long size, modified;
        /** For a duplicate: the copy that stays. */
        final File keep;
        boolean selected;

        Item(Kind kind, File file, File keep, boolean selected) {
            this.kind = kind;
            this.file = file;
            this.keep = keep;
            this.selected = selected;
            size = file.isDirectory() ? 0 : file.length();
            modified = file.lastModified();
        }

        /** Checked right before deleting: only the exact file that was shown may go, and a duplicate only while its twin exists. */
        boolean stillSafe() {
            if (kind == Kind.EMPTY) {
                String[] inside = file.list();
                return inside != null && inside.length == 0;
            }
            return file.isFile() && file.length() == size && file.lastModified() == modified
                    && (keep == null || keep.isFile() && keep.length() == size);
        }
    }

    private static final Set<String> TEMP_EXT = new HashSet<>(Arrays.asList("tmp", "temp", "crdownload", "part", "partial", "log"));
    /** Folders Android and the camera expect to find; never offered as "empty". */
    private static final Set<String> KEEP_DIRS = new HashSet<>(Arrays.asList("dcim", "camera", "pictures", "movies", "music", "download", "downloads",
            "documents", "ringtones", "alarms", "notifications", "podcasts", "audiobooks", "recordings", "screenshots", "android", "media"));

    private final File root;
    private final long now;
    private final BooleanSupplier cancelled;
    private final Predicate<File> installed;
    private final List<File> files = new ArrayList<>();
    private final List<Item> items = new ArrayList<>();

    Cleaner(File root, long now, Predicate<File> installed, BooleanSupplier cancelled) {
        this.root = root;
        this.now = now;
        this.installed = installed;
        this.cancelled = cancelled;
    }

    static String ext(String name) {
        int dot = name.lastIndexOf('.');
        return dot <= 0 ? "" : name.substring(dot + 1).toLowerCase(Locale.ROOT);
    }

    /** Path below the storage root, lower case, with forward slashes. */
    private String below(File f) {
        return f.getPath().substring(root.getPath().length()).replace(File.separatorChar, '/').toLowerCase(Locale.ROOT);
    }

    Map<Kind, List<Item>> scan(Consumer<String> progress) {
        walk(root, 0, progress);
        List<File> rest = new ArrayList<>();
        for (File f : files) {
            String path = below(f), ext = ext(f.getName());
            boolean resting = now - f.lastModified() > DAY; // a newer one may still be in use
            if (path.contains("/.thumbnails/") || TEMP_EXT.contains(ext) && resting) items.add(new Item(Kind.TEMP, f, null, true));
            else if (ext.equals("apk") || ext.equals("xapk") || ext.equals("apkm")) items.add(new Item(Kind.APK, f, null, ext.equals("apk") && installed.test(f)));
            else rest.add(f);
        }
        Set<File> handled = duplicates(rest, progress);
        for (File f : rest) {
            if (handled.contains(f)) continue;
            String path = below(f);
            long age = now - f.lastModified();
            if (path.contains("/screenshots/") && age > 30 * DAY) items.add(new Item(Kind.SCREENSHOT, f, null, false));
            else if (f.length() > 100L * 1024 * 1024) items.add(new Item(Kind.BIG, f, null, false));
            else if (path.startsWith("/download/") && age > 90 * DAY) items.add(new Item(Kind.DOWNLOAD, f, null, false));
        }
        Map<Kind, List<Item>> result = new LinkedHashMap<>();
        for (Kind k : Kind.values()) {
            List<Item> of = new ArrayList<>();
            for (Item i : items) if (i.kind == k) of.add(i);
            of.sort((x, y) -> Long.compare(y.size, x.size));
            if (!of.isEmpty()) result.put(k, of);
        }
        return result;
    }

    private void walk(File dir, int depth, Consumer<String> progress) {
        if (cancelled.getAsBoolean() || depth > 24) return;
        File[] list = dir.listFiles();
        if (list == null) return; // no access: not the same as empty
        String name = dir.getName().toLowerCase(Locale.ROOT);
        if (list.length == 0) {
            // App folders under Android/media are left alone even when empty.
            if (depth > 0 && !KEEP_DIRS.contains(name) && !name.startsWith(".") && !below(dir).startsWith("/android/"))
                items.add(new Item(Kind.EMPTY, dir, null, true));
            return;
        }
        if (depth <= 2) progress.accept(dir.getName());
        for (File f : list) {
            // Android/data and Android/obb belong to the apps themselves.
            if (depth == 1 && name.equals("android") && !f.getName().equals("media")) continue;
            if (java.nio.file.Files.isSymbolicLink(f.toPath())) continue;
            if (f.isDirectory()) walk(f, depth + 1, progress);
            else if (f.isFile() && f.length() > 0) files.add(f);
        }
    }

    /** Same size first, then the first 64 KB, then the whole content: fast, and never a guess. */
    private Set<File> duplicates(List<File> all, Consumer<String> progress) {
        Map<Long, List<File>> bySize = new HashMap<>();
        for (File f : all) if (f.length() >= 20 * 1024) bySize.computeIfAbsent(f.length(), k -> new ArrayList<>()).add(f);
        Set<File> handled = new HashSet<>();
        for (List<File> same : bySize.values()) {
            if (same.size() < 2 || cancelled.getAsBoolean()) continue;
            for (List<File> head : group(same, 64 * 1024)) {
                progress.accept(head.get(0).getName());
                List<List<File>> equal = head.get(0).length() <= 64 * 1024 ? Collections.singletonList(head) : group(head, Long.MAX_VALUE);
                for (List<File> g : equal) {
                    // The camera's copy stays; otherwise the oldest one.
                    g.sort(Comparator.comparing((File f) -> !below(f).startsWith("/dcim/")).thenComparing(File::lastModified).thenComparing(File::getPath));
                    for (File f : g.subList(1, g.size())) items.add(new Item(Kind.DUPLICATE, f, g.get(0), true));
                    handled.addAll(g); // the copy that stays must not be offered in another group
                }
            }
        }
        return handled;
    }

    private List<List<File>> group(List<File> files, long bytes) {
        Map<String, List<File>> by = new HashMap<>();
        for (File f : files) {
            String h = hash(f, bytes);
            if (h != null) by.computeIfAbsent(h, k -> new ArrayList<>()).add(f);
        }
        List<List<File>> result = new ArrayList<>();
        for (List<File> g : by.values()) if (g.size() > 1) result.add(g);
        return result;
    }

    private String hash(File f, long bytes) {
        try (InputStream in = new FileInputStream(f)) {
            MessageDigest md = MessageDigest.getInstance("SHA-256");
            byte[] b = new byte[64 * 1024];
            long left = bytes;
            for (int n; left > 0 && (n = in.read(b, 0, (int) Math.min(b.length, left))) > 0; left -= n) {
                if (cancelled.getAsBoolean()) return null;
                md.update(b, 0, n);
            }
            return hex(md.digest());
        } catch (IOException | NoSuchAlgorithmException e) {
            return null;
        }
    }

    static String hex(byte[] b) {
        StringBuilder s = new StringBuilder(b.length * 2);
        for (byte x : b) s.append(Character.forDigit(x >> 4 & 15, 16)).append(Character.forDigit(x & 15, 16));
        return s.toString();
    }
}
