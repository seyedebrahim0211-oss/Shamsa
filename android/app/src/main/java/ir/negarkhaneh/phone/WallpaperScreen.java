package ir.negarkhaneh.phone;

import android.app.WallpaperManager;
import android.content.res.ColorStateList;
import android.graphics.Bitmap;
import android.graphics.Point;
import android.hardware.display.DisplayManager;
import android.net.Uri;
import android.view.Display;
import android.view.Gravity;
import android.view.View;
import android.view.ViewGroup;
import android.widget.HorizontalScrollView;
import android.widget.ImageView;
import android.widget.LinearLayout;
import android.widget.SeekBar;
import android.widget.TextView;

import java.io.IOException;
import java.util.Collections;
import java.util.List;

/** Phone wallpaper: own pictures, pictures sent from Windows, or a built-in design; home screen, lock screen or both. */
final class WallpaperScreen extends MainActivity.Screen {
    private final Uri start;
    private final Point screen = new Point();
    private CropView preview;
    private LinearLayout rail;
    private TextView apply, send;
    private Uri picture; // null while a design is shown
    private int target, loading;

    @SuppressWarnings("deprecation")
    WallpaperScreen(MainActivity a, Uri start) {
        super(a, "والپیپر گوشی");
        this.start = start;
        a.getSystemService(DisplayManager.class).getDisplay(Display.DEFAULT_DISPLAY).getRealSize(screen);
        if (screen.x > screen.y) screen.set(screen.y, screen.x);
    }

    @Override void build(LinearLayout page) {
        preview = new CropView(a, (float) screen.y / screen.x);
        LinearLayout.LayoutParams p = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        p.gravity = Gravity.CENTER_HORIZONTAL;
        page.addView(preview, p);
        TextView hint = Ui.text(a, "بکشید تا جابه‌جا شود، با دو انگشت بزرگ کنید", 12.5f, Ui.MUTED, false);
        hint.setTextAlignment(View.TEXT_ALIGNMENT_CENTER);
        page.addView(hint, Ui.wide(6));

        HorizontalScrollView scroll = new HorizontalScrollView(a);
        scroll.setHorizontalScrollBarEnabled(false);
        rail = Ui.row(a);
        scroll.addView(rail);
        page.addView(scroll, Ui.wide(10));
        fillRail();

        page.addView(Ui.text(a, "تیره‌تر کردن برای خوانایی آیکون‌ها", 13.5f, Ui.TEXT, false), Ui.wide(12));
        SeekBar dim = new SeekBar(a);
        dim.setMax(150);
        dim.setProgressTintList(ColorStateList.valueOf(Ui.ACCENT));
        dim.setThumbTintList(ColorStateList.valueOf(Ui.ACCENT));
        dim.setMinimumHeight(Ui.dp(44));
        dim.setOnSeekBarChangeListener(new SeekBar.OnSeekBarChangeListener() {
            @Override public void onProgressChanged(SeekBar s, int value, boolean user) { preview.dim(value); }
            @Override public void onStartTrackingTouch(SeekBar s) { }
            @Override public void onStopTrackingTouch(SeekBar s) { }
        });
        page.addView(dim, Ui.wide(0));

        page.addView(Ui.choices(a, new String[]{"هر دو", "صفحهٔ اصلی", "صفحهٔ قفل"}, 0, i -> target = i), Ui.wide(6));
        apply = Ui.button(a, "تنظیم والپیپر", true, this::apply);
        page.addView(apply, Ui.wide(14));
        send = Ui.button(a, "ارسال این تصویر به رایانه", false, () -> { if (picture != null) a.sendToComputer(Collections.singletonList(picture)); });
        page.addView(send, Ui.wide(8));

        if (start != null) load(start);
        else design(0);
    }

    // ------------------------------------------------------------------ choices

    private void fillRail() {
        rail.removeAllViews();
        TextView add = Ui.button(a, "＋\nعکس", false, () -> a.pick(false, new String[]{"image/*"}, u -> load(u.get(0))));
        rail.addView(add, thumb());
        App.IO.execute(() -> {
            List<Uri> mine = Store.pictures(20);
            App.ui(() -> {
                for (int i = 0; i < mine.size(); i++) {
                    Uri u = mine.get(i);
                    ImageView v = image("تصویر ذخیره‌شده " + (i + 1));
                    v.setOnClickListener(x -> load(u));
                    rail.addView(v, thumb());
                    fill(v, () -> Imaging.load(u, 320));
                }
                for (int i = 0; i < Imaging.DESIGN_NAMES.length; i++) {
                    int index = i;
                    ImageView v = image("طرح " + Imaging.DESIGN_NAMES[i]);
                    v.setOnClickListener(x -> design(index));
                    rail.addView(v, thumb());
                    fill(v, () -> Imaging.design(index, 180, 300));
                }
                // Right to left: the row starts at its right end, where "add a picture" is.
                View scroll = (View) rail.getParent();
                scroll.post(() -> scroll.scrollTo(Math.max(0, rail.getWidth() - scroll.getWidth()), 0));
            });
        });
    }

    private LinearLayout.LayoutParams thumb() {
        LinearLayout.LayoutParams p = new LinearLayout.LayoutParams(Ui.dp(66), Ui.dp(104));
        p.setMarginEnd(Ui.dp(8));
        return p;
    }

    private ImageView image(String name) {
        ImageView v = new ImageView(a);
        v.setScaleType(ImageView.ScaleType.CENTER_CROP);
        v.setBackground(Ui.shape(Ui.RAISED, 14, 0));
        v.setClipToOutline(true);
        v.setContentDescription(name);
        return v;
    }

    private interface Source { Bitmap get() throws IOException; }

    private static void fill(ImageView v, Source source) {
        App.IO.execute(() -> {
            try {
                Bitmap b = source.get();
                App.ui(() -> v.setImageBitmap(b));
            } catch (IOException | RuntimeException e) { /* the tile stays plain */ }
        });
    }

    private void load(Uri u) { show(u, () -> Imaging.load(u, Math.min(4096, screen.y * 2))); }

    private void design(int index) { show(null, () -> Imaging.design(index, screen.x, screen.y)); }

    private void show(Uri from, Source source) {
        int mine = ++loading;
        Ui.enable(apply, false);
        App.IO.execute(() -> {
            Bitmap b = null;
            try { b = source.get(); } catch (IOException | RuntimeException e) { /* told below */ }
            Bitmap result = b;
            App.ui(() -> {
                if (mine != loading) return; // another one was tapped meanwhile
                if (result != null) {
                    picture = from;
                    preview.show(result);
                } else Ui.toast("این تصویر باز نشد");
                Ui.enable(apply, preview.hasPicture());
                Ui.enable(send, picture != null);
            });
        });
    }

    // ------------------------------------------------------------------ apply

    private void apply() {
        WallpaperManager m = WallpaperManager.getInstance(a);
        if (!m.isWallpaperSupported() || !m.isSetWallpaperAllowed()) {
            Ui.toast("این گوشی اجازهٔ تغییر والپیپر نمی‌دهد");
            return;
        }
        Ui.enable(apply, false);
        apply.setText("در حال تنظیم…");
        Bitmap b = preview.export(screen.x, screen.y);
        int which = target == 1 ? WallpaperManager.FLAG_SYSTEM : target == 2 ? WallpaperManager.FLAG_LOCK : WallpaperManager.FLAG_SYSTEM | WallpaperManager.FLAG_LOCK;
        App.IO.execute(() -> {
            boolean ok;
            try {
                ok = m.setBitmap(b, null, true, which) != 0;
            } catch (IOException | RuntimeException e) {
                ok = false;
            }
            boolean done = ok;
            App.ui(() -> {
                apply.setText("تنظیم والپیپر");
                Ui.enable(apply, true);
                Ui.toast(done ? "والپیپر عوض شد ✓" : "گوشی والپیپر را نپذیرفت");
            });
        });
    }
}
