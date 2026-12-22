package ir.negarkhaneh.phone;

import android.graphics.Bitmap;
import android.graphics.pdf.PdfDocument;
import android.net.Uri;
import android.view.View;
import android.widget.LinearLayout;
import android.widget.ProgressBar;
import android.widget.TextView;

import java.io.ByteArrayOutputStream;
import java.io.File;
import java.io.FileInputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.util.ArrayList;
import java.util.List;

/** "Compress" and "Convert": the same page with different options. Originals are never changed. */
final class ShrinkScreen extends MainActivity.Screen {
    private static final int JPG = 0, PNG = 1, WEBP = 2, PDF = 3;

    private final boolean convert;
    private final List<Uri> start;
    private final List<Store.Info> files = new ArrayList<>();
    private final List<TextView> states = new ArrayList<>();
    private final List<Uri> results = new ArrayList<>();
    private LinearLayout list, finished;
    private View imageOptions, videoOptions;
    private TextView action, summary;
    private ProgressBar bar;
    private int imageChoice, videoChoice;
    private volatile boolean running, cancelled;
    private Imaging.VideoJob job;
    private long before, after;

    ShrinkScreen(MainActivity a, boolean convert, List<Uri> start) {
        super(a, convert ? "تبدیل فرمت" : "کم‌حجم کردن");
        this.convert = convert;
        this.start = start;
        if (!convert) imageChoice = videoChoice = 1; // balanced
    }

    @Override void build(LinearLayout page) {
        page.addView(Ui.button(a, "انتخاب عکس و ویدیو", false, () -> { if (!running) a.pick(true, new String[]{"image/*", "video/*"}, this::take); }));
        list = Ui.card(a);
        list.setVisibility(View.GONE);
        page.addView(list, Ui.wide(12));

        LinearLayout images = Ui.column(a), videos = Ui.column(a);
        images.addView(Ui.text(a, convert ? "عکس‌ها به" : "کیفیت عکس", 14, Ui.TEXT, true));
        images.addView(Ui.choices(a, convert ? new String[]{"JPG", "PNG", "WebP", "PDF"} : new String[]{"بهترین کیفیت", "متعادل", "کمترین حجم"}, imageChoice, i -> imageChoice = i), Ui.wide(6));
        videos.addView(Ui.text(a, convert ? "ویدیوها به" : "کیفیت ویدیو", 14, Ui.TEXT, true));
        videos.addView(Ui.choices(a, convert ? new String[]{"MP4", "فقط صدا (M4A)"} : new String[]{"1080p", "720p", "480p"}, videoChoice, i -> videoChoice = i), Ui.wide(6));
        imageOptions = images;
        videoOptions = videos;
        images.setVisibility(View.GONE);
        videos.setVisibility(View.GONE);
        page.addView(images, Ui.wide(14));
        page.addView(videos, Ui.wide(14));

        action = Ui.button(a, convert ? "شروع تبدیل" : "شروع کم‌حجم کردن", true, this::toggle);
        Ui.enable(action, false);
        page.addView(action, Ui.wide(16));
        bar = Ui.bar(a);
        bar.setVisibility(View.INVISIBLE);
        page.addView(bar, Ui.wide(8));
        summary = Ui.text(a, "فایل اصلی دست نمی‌خورد؛ نتیجه در پوشهٔ «Negarkhaneh» ذخیره می‌شود. محل ثبت عکس (GPS) در نسخهٔ تازهٔ عکس‌ها حذف می‌شود.", 13, Ui.MUTED, false);
        page.addView(summary, Ui.wide(6));

        finished = Ui.row(a);
        finished.setVisibility(View.GONE);
        finished.addView(Ui.button(a, "ارسال به رایانه", true, () -> a.sendToComputer(new ArrayList<>(results))), Ui.share(0));
        finished.addView(Ui.button(a, "اشتراک", false, () -> a.share(results)), Ui.share(10));
        page.addView(finished, Ui.wide(12));
        if (start != null) take(start);
    }

    private void take(List<Uri> uris) {
        App.IO.execute(() -> {
            List<Store.Info> found = new ArrayList<>();
            for (Uri u : uris.subList(0, Math.min(200, uris.size()))) {
                try {
                    Store.Info i = Store.info(u);
                    if (i.image() || i.video()) found.add(i);
                } catch (SecurityException e) { /* no longer readable */ }
            }
            App.ui(() -> show(found));
        });
    }

    private void show(List<Store.Info> found) {
        if (running) return;
        if (found.isEmpty()) {
            Ui.toast("عکس یا ویدیویی انتخاب نشد");
            return;
        }
        files.clear();
        files.addAll(found);
        states.clear();
        list.removeAllViews();
        boolean image = false, video = false;
        for (Store.Info f : files) {
            image |= f.image();
            video |= f.video();
            LinearLayout row = Ui.column(a);
            TextView name = Ui.text(a, f.name, 14, Ui.TEXT, false);
            name.setSingleLine();
            name.setEllipsize(android.text.TextUtils.TruncateAt.MIDDLE);
            row.addView(name);
            TextView state = Ui.text(a, Store.size(f.size), 12.5f, Ui.MUTED, false);
            row.addView(state);
            states.add(state);
            list.addView(row, Ui.wide(list.getChildCount() == 0 ? 0 : 8));
        }
        list.setVisibility(View.VISIBLE);
        imageOptions.setVisibility(image ? View.VISIBLE : View.GONE);
        videoOptions.setVisibility(video ? View.VISIBLE : View.GONE);
        finished.setVisibility(View.GONE);
        Ui.enable(action, true);
    }

    // ------------------------------------------------------------------ work

    private void toggle() {
        if (running) {
            stop();
            return;
        }
        running = true;
        cancelled = false;
        results.clear();
        before = after = 0;
        finished.setVisibility(View.GONE);
        action.setText("توقف");
        bar.setVisibility(View.VISIBLE);
        bar.setProgress(0);
        a.keepAwake(true);
        int image = imageChoice, video = videoChoice;
        if (convert && image == PDF) App.IO.execute(() -> {
            pdf();
            App.ui(() -> next(0, image, video));
        });
        else next(0, image, video);
    }

    private void stop() {
        cancelled = true;
        if (job != null) {
            job.cancel();
            job = null;
            end();
        }
    }

    private void next(int index, int image, int video) {
        if (cancelled || index >= files.size()) {
            end();
            return;
        }
        bar.setProgress(index * 100 / files.size());
        Store.Info f = files.get(index);
        if (f.image() && convert && image == PDF) {
            next(index + 1, image, video);
            return;
        }
        say(index, "در حال انجام…", Ui.GOLD);
        if (f.image()) App.IO.execute(() -> {
            String state;
            boolean ok = false;
            try {
                state = picture(f, image);
                ok = true;
            } catch (IOException | RuntimeException | OutOfMemoryError e) {
                state = "این تصویر باز یا ذخیره نشد";
            }
            String text = state;
            int color = ok ? Ui.ACCENT : Ui.RED;
            App.ui(() -> {
                say(index, text, color);
                next(index + 1, image, video);
            });
        });
        else video(index, f, image, video);
    }

    private void say(int index, String text, int color) {
        if (index >= states.size()) return;
        states.get(index).setText(text);
        states.get(index).setTextColor(color);
    }

    private void end() {
        if (!running) return;
        running = false;
        a.keepAwake(false);
        action.setText(convert ? "شروع تبدیل" : "شروع کم‌حجم کردن");
        bar.setProgress(100);
        bar.setVisibility(View.INVISIBLE);
        if (cancelled) for (TextView s : states) if (s.getCurrentTextColor() == Ui.GOLD) { s.setText("متوقف شد"); s.setTextColor(Ui.MUTED); }
        if (!results.isEmpty()) {
            finished.setVisibility(View.VISIBLE);
            if (!convert && before > after && after > 0)
                summary.setText(Ui.fa("مجموع: از " + Store.size(before) + " به " + Store.size(after) + " رسید؛ " + (100 - after * 100 / before) + "٪ سبک‌تر"));
            else summary.setText(Ui.fa(results.size() + " فایل در پوشهٔ «Negarkhaneh» ذخیره شد"));
        }
    }

    private String picture(Store.Info f, int choice) throws IOException {
        if (!convert && f.mime.equals("image/gif")) return "تصویر متحرک است؛ برای از دست نرفتن حرکت، دست نخورد";
        Bitmap b = Imaging.load(f.uri, convert ? 8192 : Imaging.SIDES[choice]);
        Bitmap.CompressFormat format = Bitmap.CompressFormat.JPEG;
        String ext = "jpg", mime = "image/jpeg";
        int quality = convert ? 92 : Imaging.QUALITY[choice];
        if (convert && choice == PNG) {
            format = Bitmap.CompressFormat.PNG;
            ext = "png";
            mime = "image/png";
        } else if (convert && choice == WEBP || !convert && b.hasAlpha()) { // WebP keeps transparency
            format = Imaging.webp();
            ext = "webp";
            mime = "image/webp";
        } else b = Imaging.onWhite(b);
        ByteArrayOutputStream out = new ByteArrayOutputStream();
        if (!b.compress(format, quality, out)) throw new IOException("encode");
        if (!convert && f.size > 0 && out.size() >= f.size * 95 / 100) return "از قبل کم‌حجم است؛ نسخهٔ تازه‌ای ساخته نشد";
        Uri saved = Store.save(Store.safeName(Store.stem(f.name)) + (convert ? "" : "-کم‌حجم") + "." + ext, mime, out::writeTo);
        int size = out.size();
        App.ui(() -> {
            results.add(saved);
            before += Math.max(0, f.size);
            after += size;
        });
        return convert ? "ذخیره شد ✓  " + Store.size(size) : Store.size(f.size) + " ← " + Store.size(size) + " ✓";
    }

    /** All chosen pictures become one PDF, in the order they were picked. */
    private void pdf() {
        PdfDocument pdf = new PdfDocument();
        List<Integer> done = new ArrayList<>();
        String name = null;
        try {
            for (int i = 0; i < files.size() && !cancelled; i++) {
                if (!files.get(i).image()) continue;
                try {
                    Imaging.addPage(pdf, Imaging.onWhite(Imaging.load(files.get(i).uri, 2000)), done.size() + 1);
                    done.add(i);
                    if (name == null) name = Store.safeName(Store.stem(files.get(i).name));
                } catch (IOException | RuntimeException e) {
                    int bad = i;
                    App.ui(() -> say(bad, "این تصویر باز نشد", Ui.RED));
                }
            }
            if (done.isEmpty() || cancelled) return;
            Uri saved = Store.save(name + ".pdf", "application/pdf", pdf::writeTo);
            App.ui(() -> {
                results.add(saved);
                for (int i : done) say(i, "در PDF گذاشته شد ✓", Ui.ACCENT);
            });
        } catch (IOException | RuntimeException e) {
            App.ui(() -> Ui.toast("فایل PDF ساخته نشد"));
        } finally {
            pdf.close();
        }
    }

    private void video(int index, Store.Info f, int image, int choice) {
        boolean sound = convert && choice == 1;
        App.IO.execute(() -> {
            int[] v = Imaging.video(f.uri);
            App.ui(() -> {
                if (cancelled) { end(); return; }
                if (sound && v[3] == 0) {
                    say(index, "این ویدیو صدا ندارد", Ui.RED);
                    next(index + 1, image, choice);
                    return;
                }
                int side = new int[]{1080, 720, 480}[Math.min(choice, 2)];
                int wanted = new int[]{6_000_000, 2_800_000, 1_200_000}[Math.min(choice, 2)];
                // Never more bits than the source has; converting keeps size and quality.
                int bits = convert ? (v[2] > 0 ? Math.max(2_000_000, v[2]) : 0) : v[2] > 0 ? Math.min(wanted, Math.max(500_000, (int) (v[2] * .7))) : wanted;
                File temp = new File(a.getCacheDir(), "video-" + index + ".mp4");
                Imaging.VideoJob j = new Imaging.VideoJob();
                job = j;
                j.start(f.uri, temp, sound ? -1 : convert ? 0 : Imaging.heightFor(v[0], v[1], side), sound ? 0 : bits, percent -> {
                    say(index, Ui.fa("در حال انجام… " + percent + "٪"), Ui.GOLD);
                    bar.setProgress((index * 100 + percent) / files.size());
                }, error -> {
                    job = null;
                    if (error != null) {
                        temp.delete();
                        say(index, error, Ui.RED);
                        next(index + 1, image, choice);
                    } else store(index, f, temp, sound, image, choice);
                });
            });
        });
    }

    private void store(int index, Store.Info f, File temp, boolean sound, int image, int choice) {
        App.IO.execute(() -> {
            String state;
            int color = Ui.ACCENT;
            long size = temp.length();
            try {
                if (!convert && f.size > 0 && size >= f.size * 95 / 100) state = "از قبل کم‌حجم است؛ نسخهٔ تازه‌ای ساخته نشد";
                else {
                    Uri saved = Store.save(Store.safeName(Store.stem(f.name)) + (convert ? "" : "-کم‌حجم") + (sound ? ".m4a" : ".mp4"), sound ? "audio/mp4" : "video/mp4", out -> copy(temp, out));
                    App.ui(() -> {
                        results.add(saved);
                        before += Math.max(0, f.size);
                        after += size;
                    });
                    state = convert ? "ذخیره شد ✓  " + Store.size(size) : Store.size(f.size) + " ← " + Store.size(size) + " ✓";
                }
            } catch (IOException | RuntimeException e) {
                state = "ذخیره نشد؛ فضای خالی گوشی را بررسی کنید";
                color = Ui.RED;
            } finally {
                temp.delete();
            }
            String text = state;
            int c = color;
            App.ui(() -> {
                say(index, text, c);
                next(index + 1, image, choice);
            });
        });
    }

    private static void copy(File from, OutputStream out) throws IOException {
        try (InputStream in = new FileInputStream(from)) {
            byte[] b = new byte[1 << 16];
            for (int n; (n = in.read(b)) > 0; ) out.write(b, 0, n);
        }
    }

    @Override void closed() { if (running) stop(); }
}
