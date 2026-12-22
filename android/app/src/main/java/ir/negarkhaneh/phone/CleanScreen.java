package ir.negarkhaneh.phone;

import android.Manifest;
import android.app.AlertDialog;
import android.content.ContentUris;
import android.content.Intent;
import android.content.pm.PackageInfo;
import android.content.pm.PackageManager;
import android.content.res.ColorStateList;
import android.database.Cursor;
import android.graphics.Bitmap;
import android.media.ThumbnailUtils;
import android.net.Uri;
import android.os.Build;
import android.os.Environment;
import android.os.storage.StorageManager;
import android.provider.MediaStore;
import android.provider.Settings;
import android.util.LruCache;
import android.util.Size;
import android.view.View;
import android.view.ViewGroup;
import android.widget.BaseAdapter;
import android.widget.CheckBox;
import android.widget.ImageView;
import android.widget.LinearLayout;
import android.widget.ListView;
import android.widget.ProgressBar;
import android.widget.TextView;

import java.io.File;
import java.io.IOException;
import java.util.ArrayList;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;

/** Storage check: shows what is probably useless, group by group. The user decides; nothing is deleted without a second question. */
final class CleanScreen extends MainActivity.Screen {
    private LinearLayout body;
    private TextView scanText, delete;
    private Map<Cleaner.Kind, List<Cleaner.Item>> found = new LinkedHashMap<>();
    private volatile boolean closed;
    private boolean scanning, scanned, deleting;

    CleanScreen(MainActivity a) { super(a, "پاک‌سازی حافظه"); }

    private static boolean allowed() {
        return Build.VERSION.SDK_INT >= 30 ? Environment.isExternalStorageManager()
                : App.self.checkSelfPermission(Manifest.permission.WRITE_EXTERNAL_STORAGE) == PackageManager.PERMISSION_GRANTED;
    }

    @Override void build(LinearLayout page) {
        LinearLayout space = Ui.card(a);
        File root = Environment.getExternalStorageDirectory();
        long total = root.getTotalSpace(), free = root.getUsableSpace();
        int used = total <= 0 ? 0 : (int) ((total - free) * 100 / total);
        space.addView(Ui.text(a, Store.size(free) + " خالی از " + Store.size(total), 18, Ui.TEXT, true));
        ProgressBar bar = Ui.bar(a);
        bar.setProgress(used);
        if (used >= 90) bar.setProgressTintList(ColorStateList.valueOf(Ui.RED));
        space.addView(bar, Ui.wide(8));
        page.addView(space);
        body = Ui.column(a);
        page.addView(body, Ui.wide(12));
    }

    @Override void resumed() {
        if (scanning || deleting) return;
        if (scanned) showGroups();
        else if (allowed()) scan();
        else {
            body.removeAllViews();
            LinearLayout c = Ui.card(a);
            c.addView(Ui.text(a, "اجازهٔ دیدن فایل‌ها", 17, Ui.TEXT, true));
            c.addView(Ui.text(a, "برای پیدا کردن فایل‌های تکراری، موقت و پوشه‌های خالی، برنامه باید حافظه را ببیند. فهرست فایل‌ها از گوشی بیرون نمی‌رود و هیچ چیزی بدون تأیید شما پاک نمی‌شود.", 14, Ui.MUTED, false), Ui.wide(4));
            c.addView(Ui.button(a, "اجازه می‌دهم", true, this::ask), Ui.wide(12));
            body.addView(c);
        }
    }

    private void ask() {
        if (Build.VERSION.SDK_INT >= 30)
            a.startForResult(new Intent(Settings.ACTION_MANAGE_APP_ALL_FILES_ACCESS_PERMISSION, Uri.parse("package:" + a.getPackageName())), (r, d) -> { });
        else a.askPermissions(new String[]{Manifest.permission.READ_EXTERNAL_STORAGE, Manifest.permission.WRITE_EXTERNAL_STORAGE}, this::resumed);
    }

    // ------------------------------------------------------------------ scan

    private void scan() {
        scanning = true;
        body.removeAllViews();
        LinearLayout c = Ui.card(a);
        c.addView(Ui.text(a, "در حال بررسی حافظه…", 17, Ui.TEXT, true));
        scanText = Ui.text(a, "", 13, Ui.MUTED, false);
        scanText.setSingleLine();
        c.addView(scanText, Ui.wide(4));
        ProgressBar bar = Ui.bar(a);
        bar.setIndeterminate(true);
        c.addView(bar, Ui.wide(8));
        body.addView(c);
        App.IO.execute(() -> {
            long[] last = {0};
            Map<Cleaner.Kind, List<Cleaner.Item>> result;
            try {
                result = new Cleaner(Environment.getExternalStorageDirectory(), System.currentTimeMillis(), CleanScreen::installed, () -> closed).scan(name -> {
                    long now = System.currentTimeMillis();
                    if (now - last[0] < 120) return;
                    last[0] = now;
                    App.ui(() -> scanText.setText(name));
                });
            } catch (RuntimeException e) {
                android.util.Log.w("Clean", "scan failed", e);
                result = new LinkedHashMap<>();
            }
            Map<Cleaner.Kind, List<Cleaner.Item>> r = result;
            App.ui(() -> {
                if (closed) return;
                found = r;
                scanning = false;
                scanned = true;
                showGroups();
            });
        });
    }

    /** True when the same or a newer version of this APK is already installed. */
    private static boolean installed(File apk) {
        try {
            PackageManager pm = App.self.getPackageManager();
            PackageInfo file = pm.getPackageArchiveInfo(apk.getPath(), 0);
            return file != null && pm.getPackageInfo(file.packageName, 0).getLongVersionCode() >= file.getLongVersionCode();
        } catch (PackageManager.NameNotFoundException | RuntimeException e) {
            return false; // not installed, or hidden from this app: the user decides
        }
    }

    // ------------------------------------------------------------------ groups

    private List<Cleaner.Item> selected() {
        List<Cleaner.Item> list = new ArrayList<>();
        for (List<Cleaner.Item> g : found.values()) for (Cleaner.Item i : g) if (i.selected) list.add(i);
        return list;
    }

    private static long bytes(List<Cleaner.Item> items) {
        long n = 0;
        for (Cleaner.Item i : items) n += i.size;
        return n;
    }

    private void showGroups() {
        body.removeAllViews();
        if (found.isEmpty()) {
            LinearLayout c = Ui.card(a);
            c.addView(Ui.text(a, "حافظه تمیز است ✓", 17, Ui.ACCENT, true));
            c.addView(Ui.text(a, "فایل بی‌استفاده‌ای پیدا نشد.", 14, Ui.MUTED, false), Ui.wide(4));
            body.addView(c);
        }
        for (Map.Entry<Cleaner.Kind, List<Cleaner.Item>> g : found.entrySet()) {
            List<Cleaner.Item> items = g.getValue();
            int on = 0;
            for (Cleaner.Item i : items) if (i.selected) on++;
            LinearLayout c = Ui.row(a);
            c.setPadding(Ui.dp(8), Ui.dp(10), Ui.dp(16), Ui.dp(10));
            c.setBackground(Ui.touch(Ui.shape(Ui.CARD, 18, Ui.LINE), 18));
            CheckBox all = new CheckBox(a);
            all.setButtonTintList(ColorStateList.valueOf(on == 0 || on == items.size() ? Ui.ACCENT : Ui.GOLD));
            all.setChecked(on > 0);
            all.setContentDescription("انتخاب همهٔ " + g.getKey().title);
            boolean turnOn = on == 0;
            all.setOnClickListener(v -> {
                for (Cleaner.Item i : items) i.selected = turnOn;
                showGroups();
            });
            c.addView(all, new LinearLayout.LayoutParams(Ui.dp(48), Ui.dp(48)));
            LinearLayout names = Ui.column(a);
            names.addView(Ui.text(a, g.getKey().title, 16, Ui.TEXT, true));
            names.addView(Ui.text(a, g.getKey().hint, 12.5f, Ui.MUTED, false));
            names.addView(Ui.text(a, Ui.fa(on + " از " + items.size() + " انتخاب شده") + (g.getKey() == Cleaner.Kind.EMPTY ? "" : " · " + Store.size(bytes(items))), 13, Ui.GOLD, false));
            c.addView(names, Ui.share(4));
            c.addView(Ui.text(a, "دیدن", 14, Ui.ACCENT, true));
            c.setOnClickListener(v -> a.open(new ListScreen(a, g.getKey(), items)));
            body.addView(c, Ui.wide(body.getChildCount() == 0 ? 0 : 10));
        }
        List<Cleaner.Item> chosen = selected();
        delete = Ui.button(a, chosen.isEmpty() ? "چیزی انتخاب نشده" : Ui.fa("پاک کردن " + chosen.size() + " مورد") + (bytes(chosen) > 0 ? " (" + Store.size(bytes(chosen)) + ")" : ""), true, this::prepareDelete);
        Ui.enable(delete, !chosen.isEmpty());
        if (!found.isEmpty()) body.addView(delete, Ui.wide(16));
        LinearLayout more = Ui.row(a);
        more.addView(Ui.button(a, "بررسی دوباره", false, this::scan), Ui.share(0));
        // Android lets no app empty another app's cache; this opens the system's own question for all of them.
        if (Build.VERSION.SDK_INT >= 30)
            more.addView(Ui.button(a, "کش برنامه‌ها", false, () -> a.startForResult(new Intent(StorageManager.ACTION_CLEAR_APP_CACHE), (r, d) -> { })), Ui.share(10));
        body.addView(more, Ui.wide(10));
    }

    // ------------------------------------------------------------------ delete

    private void prepareDelete() {
        List<Cleaner.Item> chosen = selected();
        if (chosen.isEmpty() || deleting) return;
        Ui.enable(delete, false);
        App.IO.execute(() -> {
            Map<Cleaner.Item, Uri> media = Build.VERSION.SDK_INT >= 30 ? mediaOf(chosen) : new LinkedHashMap<>();
            App.ui(() -> {
                if (closed) return;
                Ui.enable(delete, true);
                int forever = chosen.size() - media.size();
                String text = Ui.fa(chosen.size() + " مورد") + (bytes(chosen) > 0 ? "، " + Store.size(bytes(chosen)) : "") + "\n\n";
                if (media.isEmpty()) {
                    Ui.ask(a, "پاک شود؟", text + "این فایل‌ها برای همیشه پاک می‌شوند و برگشت ندارند.",
                            "پاک کن", () -> run(chosen, media, false), "انصراف", null, null, null);
                    return;
                }
                Ui.ask(a, "پاک شود؟", text + Ui.fa(media.size() + " عکس، ویدیو یا صدا می‌تواند به سطل زبالهٔ گوشی برود: ۳۰ روز قابل برگشت است ولی تا آن زمان جا می‌گیرد.")
                                + (forever > 0 ? Ui.fa("\n" + forever + " مورد دیگر برای همیشه پاک می‌شود.") : ""),
                        "به سطل زباله", () -> run(chosen, media, true), "انصراف", null, "حذف همیشگی همه", () -> run(chosen, new LinkedHashMap<>(), false));
            });
        });
    }

    /** Which of the files the phone's media library knows; only those can go to the system trash. */
    private Map<Cleaner.Item, Uri> mediaOf(List<Cleaner.Item> items) {
        Map<Cleaner.Item, Uri> map = new LinkedHashMap<>();
        Uri table = MediaStore.Files.getContentUri(MediaStore.VOLUME_EXTERNAL_PRIMARY);
        String[] columns = {MediaStore.Files.FileColumns._ID, MediaStore.Files.FileColumns.MEDIA_TYPE};
        for (Cleaner.Item i : items) {
            if (i.kind == Cleaner.Kind.EMPTY || i.kind == Cleaner.Kind.TEMP || i.kind == Cleaner.Kind.APK) continue;
            try (Cursor c = a.getContentResolver().query(table, columns, MediaStore.MediaColumns.DATA + "=?", new String[]{i.file.getPath()}, null)) {
                if (c == null || !c.moveToFirst()) continue;
                int type = c.getInt(1);
                Uri of = type == MediaStore.Files.FileColumns.MEDIA_TYPE_IMAGE ? MediaStore.Images.Media.getContentUri(MediaStore.VOLUME_EXTERNAL_PRIMARY)
                        : type == MediaStore.Files.FileColumns.MEDIA_TYPE_VIDEO ? MediaStore.Video.Media.getContentUri(MediaStore.VOLUME_EXTERNAL_PRIMARY)
                        : type == MediaStore.Files.FileColumns.MEDIA_TYPE_AUDIO ? MediaStore.Audio.Media.getContentUri(MediaStore.VOLUME_EXTERNAL_PRIMARY) : null;
                if (of != null) map.put(i, ContentUris.withAppendedId(of, c.getLong(0)));
            } catch (RuntimeException e) { /* treated as an ordinary file */ }
        }
        return map;
    }

    private void run(List<Cleaner.Item> chosen, Map<Cleaner.Item, Uri> media, boolean trash) {
        deleting = true;
        Ui.enable(delete, false);
        delete.setText("در حال پاک کردن…");
        App.IO.execute(() -> {
            List<Cleaner.Item> gone = new ArrayList<>(), toTrash = new ArrayList<>();
            List<String> paths = new ArrayList<>();
            int skipped = 0;
            for (Cleaner.Item i : chosen) {
                if (!i.stillSafe()) skipped++; // changed since the check: leave it alone
                else if (trash && media.containsKey(i)) toTrash.add(i);
                else if (i.file.delete()) {
                    gone.add(i);
                    paths.add(i.file.getPath());
                } else skipped++;
            }
            // Lets the gallery forget deleted files.
            if (!paths.isEmpty()) android.media.MediaScannerConnection.scanFile(App.self, paths.toArray(new String[0]), null, null);
            int left = skipped;
            App.ui(() -> trash(toTrash, media, gone, left));
        });
    }

    private void trash(List<Cleaner.Item> items, Map<Cleaner.Item, Uri> media, List<Cleaner.Item> gone, int skipped) {
        if (items.isEmpty() || Build.VERSION.SDK_INT < 30 || closed) {
            finish(gone, 0, skipped);
            return;
        }
        List<Cleaner.Item> now = items.subList(0, Math.min(1000, items.size()));
        List<Uri> uris = new ArrayList<>();
        for (Cleaner.Item i : now) uris.add(media.get(i));
        try {
            a.startForResult(MediaStore.createTrashRequest(a.getContentResolver(), uris, true).getIntentSender(), ok -> {
                if (ok) gone.addAll(now);
                finish(gone, ok ? now.size() : 0, skipped + (ok ? items.size() - now.size() : items.size()));
            });
        } catch (RuntimeException e) {
            finish(gone, 0, skipped + items.size());
        }
    }

    private void finish(List<Cleaner.Item> gone, int trashed, int skipped) {
        deleting = false;
        if (closed) return;
        long freed = bytes(gone);
        for (List<Cleaner.Item> g : found.values()) g.removeAll(gone);
        found.values().removeIf(List::isEmpty);
        showGroups();
        Ui.toast(gone.isEmpty() ? "چیزی پاک نشد" : Ui.fa(gone.size() + " مورد پاک شد") + (freed > 0 ? "، " + Store.size(freed) : "")
                + (trashed > 0 ? Ui.fa(" (" + trashed + " تا در سطل زباله)") : "") + (skipped > 0 ? Ui.fa("؛ " + skipped + " مورد دست نخورد") : ""));
    }

    @Override void closed() { closed = true; }

    // ------------------------------------------------------------------ one group

    /** Every file of a group with its picture, folder and size. */
    static final class ListScreen extends MainActivity.Screen {
        private final List<Cleaner.Item> items;
        private final LruCache<String, Bitmap> pictures = new LruCache<>(120);

        ListScreen(MainActivity a, Cleaner.Kind kind, List<Cleaner.Item> items) {
            super(a, kind.title);
            this.items = items;
        }

        @Override boolean scrolls() { return false; }

        @Override void build(LinearLayout page) {
            ListView list = new ListView(a);
            list.setDivider(null);
            list.setSelector(android.R.color.transparent);
            BaseAdapter adapter = new BaseAdapter() {
                @Override public int getCount() { return items.size(); }
                @Override public Object getItem(int i) { return items.get(i); }
                @Override public long getItemId(int i) { return i; }
                @Override public View getView(int i, View old, ViewGroup parent) { return row(items.get(i), old); }
            };
            list.setAdapter(adapter);
            list.setOnItemClickListener((p, v, i, id) -> {
                items.get(i).selected = !items.get(i).selected;
                adapter.notifyDataSetChanged();
            });
            list.setOnItemLongClickListener((p, v, i, id) -> {
                details(items.get(i));
                return true;
            });
            page.addView(Ui.text(a, "برای انتخاب بزنید، برای جزئیات نگه دارید.", 13, Ui.MUTED, false));
            page.addView(list, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, 0, 1));
        }

        private void details(Cleaner.Item i) {
            String text = i.file.getPath() + (i.kind == Cleaner.Kind.EMPTY ? "" : "\n" + Store.size(i.size))
                    + (i.keep == null ? "" : "\n\nنسخه‌ای که می‌ماند:\n" + i.keep.getPath());
            AlertDialog d = Ui.ask(a, i.file.getName(), text, "بستن", null, null, null, null, null);
            d.setCanceledOnTouchOutside(true);
        }

        private static final class Row {
            ImageView picture;
            TextView name, info;
            CheckBox check;
            String path;
        }

        private View row(Cleaner.Item item, View old) {
            Row r;
            if (old == null) {
                r = new Row();
                LinearLayout l = Ui.row(a);
                l.setPadding(0, Ui.dp(6), 0, Ui.dp(6));
                r.picture = new ImageView(a);
                r.picture.setScaleType(ImageView.ScaleType.CENTER_CROP);
                r.picture.setBackground(Ui.shape(Ui.RAISED, 10, 0));
                r.picture.setClipToOutline(true);
                l.addView(r.picture, new LinearLayout.LayoutParams(Ui.dp(52), Ui.dp(52)));
                LinearLayout names = Ui.column(a);
                r.name = Ui.text(a, "", 14, Ui.TEXT, false);
                r.name.setSingleLine();
                r.name.setEllipsize(android.text.TextUtils.TruncateAt.MIDDLE);
                r.info = Ui.text(a, "", 12, Ui.MUTED, false);
                r.info.setSingleLine();
                r.info.setEllipsize(android.text.TextUtils.TruncateAt.START);
                names.addView(r.name);
                names.addView(r.info);
                l.addView(names, Ui.share(12));
                r.check = new CheckBox(a);
                r.check.setButtonTintList(ColorStateList.valueOf(Ui.ACCENT));
                r.check.setClickable(false);
                r.check.setFocusable(false);
                l.addView(r.check);
                l.setTag(r);
                old = l;
            } else r = (Row) old.getTag();
            String path = item.file.getPath();
            r.path = path;
            r.name.setText(item.file.getName());
            String folder = item.file.getParent();
            r.info.setText((item.kind == Cleaner.Kind.EMPTY ? "" : Store.size(item.size) + " · ") + (folder == null ? "" : folder.replaceFirst("^/storage/emulated/0/?", "")));
            r.check.setChecked(item.selected);
            r.picture.setImageBitmap(pictures.get(path));
            if (pictures.get(path) == null) picture(item.file, r);
            return old;
        }

        private void picture(File f, Row r) {
            String mime = Store.mimeOf(f.getName()), path = f.getPath();
            boolean video = mime.startsWith("video/");
            if (!video && !mime.startsWith("image/")) return;
            App.IO.execute(() -> {
                if (!path.equals(r.path)) return; // scrolled away already
                try {
                    Size size = new Size(160, 160);
                    Bitmap b = video ? ThumbnailUtils.createVideoThumbnail(f, size, null) : ThumbnailUtils.createImageThumbnail(f, size, null);
                    App.ui(() -> {
                        pictures.put(path, b);
                        if (path.equals(r.path)) r.picture.setImageBitmap(b);
                    });
                } catch (IOException | RuntimeException e) { /* no preview */ }
            });
        }
    }
}
