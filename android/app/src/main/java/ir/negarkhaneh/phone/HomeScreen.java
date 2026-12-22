package ir.negarkhaneh.phone;

import android.content.Intent;
import android.content.res.ColorStateList;
import android.net.Uri;
import android.provider.Settings;
import android.view.View;
import android.widget.CheckBox;
import android.widget.ImageView;
import android.widget.LinearLayout;
import android.widget.TextView;

import java.io.IOException;

/** Four services, the link with the computer and updates. Nothing else. */
final class HomeScreen extends MainActivity.Screen {
    private TextView linkTitle, linkText, linkButton, updateText, updateButton;
    private LinearLayout linkButtons;

    HomeScreen(MainActivity a) { super(a, "نگارخانه"); }

    @Override void build(LinearLayout page) {
        LinearLayout head = Ui.row(a);
        head.setPadding(0, Ui.dp(12), 0, Ui.dp(6));
        ImageView logo = new ImageView(a);
        logo.setImageResource(R.drawable.ic_star);
        head.addView(logo, new LinearLayout.LayoutParams(Ui.dp(72), Ui.dp(72)));
        LinearLayout names = Ui.column(a);
        names.addView(Ui.text(a, "نگارخانه", 26, Ui.TEXT, true));
        names.addView(Ui.text(a, "همراه گوشی، در کنار ویندوز", 14, Ui.MUTED, false));
        head.addView(names, Ui.share(4));
        page.addView(head);

        LinearLayout one = Ui.row(a), two = Ui.row(a);
        one.addView(tile("والپیپر", "عکس خودتان یا طرح ایرانی", 0xFF14B8A6, () -> a.open(new WallpaperScreen(a, null))), Ui.share(0));
        one.addView(tile("کم‌حجم کردن", "عکس و ویدیو", 0xFFE9C46A, () -> a.open(new ShrinkScreen(a, false, null))), Ui.share(12));
        two.addView(tile("تبدیل فرمت", "عکس، PDF، ویدیو و صدا", 0xFFA78BFA, () -> a.open(new ShrinkScreen(a, true, null))), Ui.share(0));
        two.addView(tile("پاک‌سازی حافظه", "فایل‌های بی‌استفاده", 0xFFF87171, () -> a.open(new CleanScreen(a))), Ui.share(12));
        page.addView(one, Ui.wide(8));
        page.addView(two, Ui.wide(12));

        LinearLayout link = Ui.card(a);
        linkTitle = Ui.text(a, "", 17, Ui.TEXT, true);
        linkText = Ui.text(a, "", 13.5f, Ui.MUTED, false);
        link.addView(linkTitle);
        link.addView(linkText, Ui.wide(2));
        linkButtons = Ui.row(a);
        linkButton = Ui.button(a, "", true, this::linkClicked);
        linkButtons.addView(linkButton, Ui.share(0));
        link.addView(linkButtons, Ui.wide(10));
        page.addView(link, Ui.wide(16));

        LinearLayout update = Ui.card(a);
        update.addView(Ui.text(a, "به‌روزرسانی", 17, Ui.TEXT, true));
        updateText = Ui.text(a, Ui.fa("نسخهٔ " + BuildConfig.VERSION_NAME), 13.5f, Ui.MUTED, false);
        update.addView(updateText, Ui.wide(2));
        CheckBox auto = new CheckBox(a);
        auto.setText("دانلود خودکار نسخهٔ تازه روی وای‌فای");
        auto.setTypeface(Ui.regular);
        auto.setTextColor(Ui.TEXT);
        auto.setButtonTintList(ColorStateList.valueOf(Ui.ACCENT));
        auto.setMinHeight(Ui.dp(48));
        auto.setChecked(App.prefs().getBoolean("autoUpdate", true));
        auto.setOnCheckedChangeListener((v, on) -> App.prefs().edit().putBoolean("autoUpdate", on).apply());
        update.addView(auto, Ui.wide(4));
        updateButton = Ui.button(a, "بررسی نسخهٔ تازه", false, this::updateClicked);
        update.addView(updateButton, Ui.wide(6));
        page.addView(update, Ui.wide(12));

        page.addView(Ui.text(a, "عکس‌ها و ویدیوها روی خود گوشی پردازش می‌شوند و به هیچ سروری فرستاده نمی‌شوند.", 12.5f, Ui.MUTED, false), Ui.wide(14));
        peersChanged();
    }

    private View tile(String title, String hint, int color, Runnable click) {
        LinearLayout t = Ui.column(a);
        t.setPadding(Ui.dp(16), Ui.dp(16), Ui.dp(16), Ui.dp(16));
        t.setMinimumHeight(Ui.dp(132));
        t.setBackground(Ui.touch(Ui.shape(Ui.CARD, 20, Ui.LINE), 20));
        View mark = new View(a);
        mark.setBackground(Ui.shape(color, 6, 0));
        t.addView(mark, new LinearLayout.LayoutParams(Ui.dp(34), Ui.dp(8)));
        t.addView(Ui.text(a, title, 18, Ui.TEXT, true), Ui.wide(16));
        t.addView(Ui.text(a, hint, 12.5f, Ui.MUTED, false), Ui.wide(2));
        t.setOnClickListener(v -> click.run());
        return t;
    }

    @Override void resumed() {
        peersChanged();
        updateChanged();
    }

    // ------------------------------------------------------------------ computer

    void peersChanged() {
        if (linkTitle == null) return;
        Link l = Link.get();
        boolean known = !Link.trustedComputer().isEmpty(), here = l != null && l.computer() != null;
        linkTitle.setText(known ? (here ? "● " : "○ ") + Link.trustedName() : "اتصال به رایانه");
        linkTitle.setTextColor(here ? Ui.ACCENT : Ui.TEXT);
        linkText.setText(here ? "وصل است. فایل‌هایی که از ویندوز می‌فرستید، وقتی این برنامه باز است خودکار دریافت می‌شود."
                : known ? "الان در شبکه دیده نمی‌شود. «انتقال نزدیک» را در نگارخانهٔ ویندوز باز کنید."
                : "یک بار وصل شوید تا والپیپر و فایل بین گوشی و نگارخانهٔ ویندوز جابه‌جا شود.");
        linkButton.setText(here ? "ارسال فایل به رایانه" : known ? "جستجوی دوباره" : "پیدا کردن رایانه");
        if (known && linkButtons.getChildCount() == 1)
            linkButtons.addView(Ui.button(a, "قطع اتصال", false, () -> Ui.ask(a, "قطع اتصال", "این رایانه فراموش شود؟ برای دریافت بعدی دوباره پرسیده می‌شود.",
                    "فراموش کن", () -> { Link.forget(); peersChanged(); }, "انصراف", null, null, null)), Ui.share(10));
        else if (!known && linkButtons.getChildCount() == 2) linkButtons.removeViewAt(1);
    }

    private void linkClicked() {
        Link l = Link.get();
        if (l == null) return;
        if (l.computer() != null) a.pick(true, new String[]{"*/*"}, a::sendToComputer);
        else if (!Link.trustedComputer().isEmpty()) {
            Ui.enable(linkButton, false);
            linkText.setText("در حال جستجو…");
            l.search(() -> { Ui.enable(linkButton, true); peersChanged(); });
        } else a.chooseComputer(this::peersChanged);
    }

    // ------------------------------------------------------------------ update

    void updateChanged() {
        if (updateButton == null || Updater.ready == null) return;
        updateText.setText(Ui.fa("نسخهٔ " + Updater.readyVersion + " دانلود و تأیید شده و آمادهٔ نصب است"));
        updateText.setTextColor(Ui.GOLD);
        updateButton.setText("نصب نسخهٔ تازه");
    }

    private void updateClicked() {
        if (Updater.ready == null) {
            Updater.check(s -> updateText.setText(s), this::updateChanged);
            return;
        }
        if (!a.getPackageManager().canRequestPackageInstalls()) {
            Ui.ask(a, "اجازهٔ نصب", "اندروید برای به‌روزرسانی خود برنامه یک بار اجازه می‌خواهد. در صفحهٔ بعد «نگارخانه» را مجاز کنید و برگردید.",
                    "باز کردن تنظیمات", () -> a.startForResult(new Intent(Settings.ACTION_MANAGE_UNKNOWN_APP_SOURCES, Uri.parse("package:" + a.getPackageName())),
                            (r, d) -> { if (a.getPackageManager().canRequestPackageInstalls()) install(); }), "بعداً", null, null, null);
            return;
        }
        install();
    }

    private void install() {
        Ui.enable(updateButton, false);
        App.IO.execute(() -> {
            try {
                Updater.install(a);
            } catch (IOException | RuntimeException e) {
                App.ui(() -> Ui.toast("نصب نسخهٔ تازه شروع نشد"));
            }
            App.ui(() -> Ui.enable(updateButton, true));
        });
    }
}
