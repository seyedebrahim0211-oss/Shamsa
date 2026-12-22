package ir.negarkhaneh.phone;

import android.app.AlertDialog;
import android.content.Context;
import android.content.res.ColorStateList;
import android.graphics.Color;
import android.graphics.Typeface;
import android.graphics.drawable.Drawable;
import android.graphics.drawable.GradientDrawable;
import android.graphics.drawable.RippleDrawable;
import android.view.Gravity;
import android.view.View;
import android.view.ViewGroup;
import android.widget.HorizontalScrollView;
import android.widget.LinearLayout;
import android.widget.ProgressBar;
import android.widget.TextView;
import android.widget.Toast;

import java.util.function.IntConsumer;

/** One look for the whole app: colours, Persian font and the few building blocks the screens use. */
final class Ui {
    static final int CARD = 0xFF12203F, RAISED = 0xFF1B2D55, LINE = 0xFF2A3F6B, TEXT = 0xFFF1F5FB, MUTED = 0xFFA9B6D0,
            ACCENT = 0xFF14B8A6, DEEP = 0xFF0F766E, GOLD = 0xFFE9C46A, RED = 0xFFF87171;
    static Typeface regular, bold;
    private static float density;

    private Ui() { }

    static void init(Context c) {
        density = c.getResources().getDisplayMetrics().density;
        regular = Typeface.createFromAsset(c.getAssets(), "fonts/Vazirmatn-Regular.ttf");
        bold = Typeface.createFromAsset(c.getAssets(), "fonts/Vazirmatn-Bold.ttf");
    }

    static int dp(float v) { return Math.round(v * density); }

    static String fa(String s) {
        StringBuilder b = new StringBuilder(s);
        for (int i = 0; i < b.length(); i++) if (b.charAt(i) >= '0' && b.charAt(i) <= '9') b.setCharAt(i, (char) (b.charAt(i) - '0' + '۰'));
        return b.toString();
    }

    static void toast(String text) { Toast.makeText(App.self, text, Toast.LENGTH_LONG).show(); }

    static TextView text(Context c, String s, float size, int color, boolean strong) {
        TextView t = new TextView(c);
        t.setText(s);
        t.setTextSize(size);
        t.setTextColor(color);
        t.setTypeface(strong ? bold : regular);
        t.setTextAlignment(View.TEXT_ALIGNMENT_VIEW_START);
        return t;
    }

    static GradientDrawable shape(int color, float radius, int border) {
        GradientDrawable d = new GradientDrawable();
        d.setColor(color);
        d.setCornerRadius(dp(radius));
        if (border != 0) d.setStroke(dp(1), border);
        return d;
    }

    static Drawable touch(Drawable d, float radius) {
        return new RippleDrawable(ColorStateList.valueOf(0x33FFFFFF), d, shape(Color.WHITE, radius, 0));
    }

    static LinearLayout column(Context c) {
        LinearLayout l = new LinearLayout(c);
        l.setOrientation(LinearLayout.VERTICAL);
        return l;
    }

    static LinearLayout row(Context c) {
        LinearLayout l = new LinearLayout(c);
        l.setGravity(Gravity.CENTER_VERTICAL);
        return l;
    }

    static LinearLayout card(Context c) {
        LinearLayout l = column(c);
        l.setPadding(dp(16), dp(14), dp(16), dp(14));
        l.setBackground(shape(CARD, 20, LINE));
        return l;
    }

    static LinearLayout.LayoutParams wide(int top) {
        LinearLayout.LayoutParams p = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        p.topMargin = dp(top);
        return p;
    }

    static LinearLayout.LayoutParams share(int start) {
        LinearLayout.LayoutParams p = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1);
        p.setMarginStart(dp(start));
        return p;
    }

    static TextView button(Context c, String s, boolean main, Runnable click) {
        TextView t = text(c, s, 15, main ? Color.WHITE : TEXT, true);
        t.setGravity(Gravity.CENTER);
        t.setTextAlignment(View.TEXT_ALIGNMENT_CENTER);
        t.setMinHeight(dp(48));
        t.setPadding(dp(14), dp(8), dp(14), dp(8));
        GradientDrawable d = shape(RAISED, 14, main ? 0 : LINE);
        if (main) {
            d = new GradientDrawable(GradientDrawable.Orientation.TL_BR, new int[]{DEEP, 0xFF0D9488});
            d.setCornerRadius(dp(14));
        }
        t.setBackground(touch(d, 14));
        t.setOnClickListener(v -> click.run());
        return t;
    }

    static void enable(View v, boolean on) {
        v.setEnabled(on);
        v.setAlpha(on ? 1 : .45f);
    }

    static ProgressBar bar(Context c) {
        ProgressBar p = new ProgressBar(c, null, android.R.attr.progressBarStyleHorizontal);
        p.setMax(100);
        p.setProgressTintList(ColorStateList.valueOf(ACCENT));
        p.setProgressBackgroundTintList(ColorStateList.valueOf(LINE));
        return p;
    }

    /** A row of choices; exactly one is on. */
    static View choices(Context c, String[] names, int selected, IntConsumer changed) {
        LinearLayout row = row(c);
        TextView[] all = new TextView[names.length];
        Runnable[] paint = new Runnable[1];
        int[] now = {selected};
        for (int i = 0; i < names.length; i++) {
            int index = i;
            TextView t = text(c, names[i], 14, TEXT, false);
            t.setGravity(Gravity.CENTER);
            t.setMinHeight(dp(44));
            t.setPadding(dp(14), dp(6), dp(14), dp(6));
            t.setOnClickListener(v -> {
                now[0] = index;
                paint[0].run();
                changed.accept(index);
            });
            LinearLayout.LayoutParams p = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT);
            p.setMarginEnd(dp(8));
            row.addView(t, p);
            all[i] = t;
        }
        paint[0] = () -> {
            for (int i = 0; i < all.length; i++) {
                boolean on = i == now[0];
                all[i].setBackground(touch(shape(on ? DEEP : RAISED, 13, on ? ACCENT : LINE), 13));
                all[i].setTypeface(on ? bold : regular);
                all[i].setSelected(on);
            }
        };
        paint[0].run();
        HorizontalScrollView scroll = new HorizontalScrollView(c);
        scroll.setHorizontalScrollBarEnabled(false);
        scroll.addView(row);
        return scroll;
    }

    /** Dialog with the app's font; any label may be null. */
    static AlertDialog ask(Context c, String title, String message, String yes, Runnable onYes, String no, Runnable onNo, String third, Runnable onThird) {
        AlertDialog.Builder b = new AlertDialog.Builder(c, android.R.style.Theme_DeviceDefault_Dialog_Alert).setTitle(title).setMessage(message);
        if (yes != null) b.setPositiveButton(yes, (d, w) -> { if (onYes != null) onYes.run(); });
        if (no != null) b.setNegativeButton(no, (d, w) -> { if (onNo != null) onNo.run(); });
        if (third != null) b.setNeutralButton(third, (d, w) -> { if (onThird != null) onThird.run(); });
        if (onNo != null) b.setOnCancelListener(d -> onNo.run());
        AlertDialog d = b.create();
        d.show();
        d.getWindow().getDecorView().setLayoutDirection(View.LAYOUT_DIRECTION_RTL);
        TextView body = d.findViewById(android.R.id.message);
        if (body != null) body.setTypeface(regular);
        return d;
    }
}
