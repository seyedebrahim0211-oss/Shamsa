package ir.negarkhaneh.phone;

import android.app.Activity;
import android.app.AlertDialog;
import android.content.ActivityNotFoundException;
import android.content.ClipData;
import android.content.Intent;
import android.content.IntentSender;
import android.net.Uri;
import android.os.Bundle;
import android.util.SparseArray;
import android.view.Gravity;
import android.view.View;
import android.view.ViewGroup;
import android.view.WindowManager;
import android.widget.FrameLayout;
import android.widget.LinearLayout;
import android.widget.ProgressBar;
import android.widget.ScrollView;
import android.widget.TextView;

import java.util.ArrayDeque;
import java.util.ArrayList;
import java.util.List;
import java.util.function.BiConsumer;
import java.util.function.Consumer;

/** The only activity: shows one {@link Screen} at a time, keeps the link with Windows and hands out pickers and permissions. */
public final class MainActivity extends Activity implements Link.Listener {
    /** One page of the app. */
    abstract static class Screen {
        final MainActivity a;
        final String title;

        Screen(MainActivity a, String title) {
            this.a = a;
            this.title = title;
        }

        /** Fills the page; called once. */
        abstract void build(LinearLayout page);

        void resumed() { }
        void closed() { }
        /** True when the back button was used for something inside the page. */
        boolean back() { return false; }
        /** Pages with their own list scroll by themselves. */
        boolean scrolls() { return true; }

        private View view;
    }

    private final ArrayDeque<Screen> stack = new ArrayDeque<>();
    private final SparseArray<BiConsumer<Integer, Intent>> results = new SparseArray<>();
    private final Runnable closeLink = this::closeLink;
    private int nextRequest = 100;
    private FrameLayout root;
    private LinearLayout transfer;
    private TextView transferText;
    private ProgressBar transferBar;
    private HomeScreen home;

    @Override protected void onCreate(Bundle state) {
        super.onCreate(state);
        LinearLayout frame = Ui.column(this);
        frame.setLayoutDirection(View.LAYOUT_DIRECTION_RTL);
        root = new FrameLayout(this);
        frame.addView(root, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, 0, 1));

        transfer = Ui.card(this);
        transferText = Ui.text(this, "", 14, Ui.TEXT, true);
        transferBar = Ui.bar(this);
        transfer.addView(transferText);
        transfer.addView(transferBar, Ui.wide(6));
        transfer.setVisibility(View.GONE);
        LinearLayout.LayoutParams p = Ui.wide(4);
        p.setMargins(Ui.dp(12), Ui.dp(4), Ui.dp(12), Ui.dp(10));
        frame.addView(transfer, p);
        setContentView(frame);

        home = new HomeScreen(this);
        open(home);
        shared(getIntent());
        Updater.auto(home::updateChanged);
    }

    @Override protected void onNewIntent(Intent intent) {
        super.onNewIntent(intent);
        shared(intent);
    }

    /** Pictures and videos shared from the gallery go straight to "compress". */
    @SuppressWarnings("deprecation")
    private void shared(Intent i) {
        if (i == null || i.getAction() == null) return;
        List<Uri> uris = new ArrayList<>();
        if (Intent.ACTION_SEND.equals(i.getAction())) {
            Uri u = i.getParcelableExtra(Intent.EXTRA_STREAM);
            if (u != null) uris.add(u);
        } else if (Intent.ACTION_SEND_MULTIPLE.equals(i.getAction())) {
            ArrayList<Uri> list = i.getParcelableArrayListExtra(Intent.EXTRA_STREAM);
            if (list != null) for (Uri u : list) if (u != null) uris.add(u);
        }
        i.setAction(null); // not again after the app was in the background
        // Only content other apps offer; a file path could point into this app's own storage.
        uris.removeIf(u -> !"content".equals(u.getScheme()));
        if (!uris.isEmpty()) open(new ShrinkScreen(this, false, uris));
    }

    // ------------------------------------------------------------------ pages

    void open(Screen s) {
        LinearLayout outer = Ui.column(this);
        if (!stack.isEmpty()) {
            LinearLayout head = Ui.row(this);
            head.setPadding(Ui.dp(8), Ui.dp(8), Ui.dp(16), Ui.dp(4));
            TextView back = Ui.text(this, "→", 24, Ui.TEXT, true);
            back.setGravity(Gravity.CENTER);
            back.setContentDescription("بازگشت");
            back.setBackground(Ui.touch(Ui.shape(0, 24, 0), 24));
            back.setOnClickListener(v -> onBackPressed());
            head.addView(back, new LinearLayout.LayoutParams(Ui.dp(48), Ui.dp(48)));
            TextView title = Ui.text(this, s.title, 20, Ui.TEXT, true);
            LinearLayout.LayoutParams tp = Ui.share(4);
            head.addView(title, tp);
            outer.addView(head);
        }
        LinearLayout page = Ui.column(this);
        page.setPadding(Ui.dp(16), Ui.dp(8), Ui.dp(16), Ui.dp(24));
        s.build(page);
        LinearLayout.LayoutParams rest = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, 0, 1);
        if (s.scrolls()) {
            ScrollView scroll = new ScrollView(this);
            scroll.setFillViewport(true);
            scroll.addView(page);
            outer.addView(scroll, rest);
        } else outer.addView(page, rest);
        s.view = outer;
        if (!stack.isEmpty()) stack.peek().view.setVisibility(View.GONE);
        stack.push(s);
        root.addView(outer);
        outer.setAlpha(0);
        outer.setTranslationY(Ui.dp(14));
        outer.animate().alpha(1).translationY(0).setDuration(180);
        s.resumed();
    }

    @SuppressWarnings("deprecation")
    @Override public void onBackPressed() {
        if (stack.peek() != null && stack.peek().back()) return;
        if (stack.size() <= 1) {
            super.onBackPressed();
            return;
        }
        Screen s = stack.pop();
        s.closed();
        root.removeView(s.view);
        stack.peek().view.setVisibility(View.VISIBLE);
        stack.peek().resumed();
    }

    void keepAwake(boolean on) {
        if (on) getWindow().addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);
        else getWindow().clearFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);
    }

    @Override protected void onStart() {
        super.onStart();
        App.MAIN.removeCallbacks(closeLink);
        Link.start(this);
    }

    @Override protected void onResume() {
        super.onResume();
        if (stack.peek() != null) stack.peek().resumed();
    }

    @Override protected void onStop() {
        super.onStop();
        // Picking a file also leaves this screen for a moment, so the link stays a little longer.
        App.MAIN.postDelayed(closeLink, 90_000);
    }

    private void closeLink() {
        Link l = Link.get();
        if (l != null && l.receiving()) App.MAIN.postDelayed(closeLink, 30_000);
        else Link.stop();
    }

    @Override protected void onDestroy() {
        for (Screen s : stack) s.closed();
        App.MAIN.removeCallbacks(closeLink);
        Link.stop();
        super.onDestroy();
    }

    // ------------------------------------------------------------------ results

    @SuppressWarnings("deprecation")
    void startForResult(Intent i, BiConsumer<Integer, Intent> result) {
        int code = nextRequest++;
        results.put(code, result);
        try {
            startActivityForResult(i, code);
        } catch (ActivityNotFoundException | SecurityException e) {
            results.remove(code);
            Ui.toast("این گوشی صفحهٔ لازم را ندارد");
        }
    }

    @SuppressWarnings("deprecation")
    void startForResult(IntentSender sender, Consumer<Boolean> result) {
        int code = nextRequest++;
        results.put(code, (r, d) -> result.accept(r == RESULT_OK));
        try {
            startIntentSenderForResult(sender, code, null, 0, 0, 0);
        } catch (IntentSender.SendIntentException e) {
            results.remove(code);
            result.accept(false);
        }
    }

    @Override protected void onActivityResult(int code, int result, Intent data) {
        BiConsumer<Integer, Intent> r = results.get(code);
        results.remove(code);
        if (r != null) r.accept(result, data);
    }

    void askPermissions(String[] names, Runnable then) {
        int code = nextRequest++;
        results.put(code, (r, d) -> then.run());
        requestPermissions(names, code);
    }

    @Override public void onRequestPermissionsResult(int code, String[] names, int[] granted) {
        BiConsumer<Integer, Intent> r = results.get(code);
        results.remove(code);
        if (r != null) r.accept(0, null);
    }

    /** The system's own picker: no storage permission needed, and only the chosen files are visible to the app. */
    void pick(boolean many, String[] types, Consumer<List<Uri>> chosen) {
        Intent i = new Intent(Intent.ACTION_GET_CONTENT).addCategory(Intent.CATEGORY_OPENABLE).setType(types.length == 1 ? types[0] : "*/*")
                .putExtra(Intent.EXTRA_ALLOW_MULTIPLE, many);
        if (types.length > 1) i.putExtra(Intent.EXTRA_MIME_TYPES, types);
        startForResult(i, (r, d) -> {
            if (r != RESULT_OK || d == null) return;
            List<Uri> uris = new ArrayList<>();
            ClipData clip = d.getClipData();
            if (clip != null) for (int n = 0; n < clip.getItemCount(); n++) uris.add(clip.getItemAt(n).getUri());
            else if (d.getData() != null) uris.add(d.getData());
            uris.removeIf(u -> u == null);
            if (!uris.isEmpty()) chosen.accept(uris);
        });
    }

    void share(List<Uri> uris) {
        if (uris.isEmpty()) return;
        ArrayList<Uri> list = new ArrayList<>(uris);
        Intent i = new Intent(list.size() == 1 ? Intent.ACTION_SEND : Intent.ACTION_SEND_MULTIPLE);
        String type = getContentResolver().getType(list.get(0));
        i.setType(list.size() == 1 && type != null ? type : "*/*");
        if (list.size() == 1) i.putExtra(Intent.EXTRA_STREAM, list.get(0));
        else i.putParcelableArrayListExtra(Intent.EXTRA_STREAM, list);
        ClipData clip = ClipData.newRawUri("", list.get(0));
        for (int n = 1; n < list.size(); n++) clip.addItem(new ClipData.Item(list.get(n)));
        i.setClipData(clip);
        i.addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION);
        startActivity(Intent.createChooser(i, "اشتراک"));
    }

    // ------------------------------------------------------------------ Windows

    /** Sends to the trusted computer, or lets the user choose one first. */
    void sendToComputer(List<Uri> uris) {
        Link l = Link.get();
        if (l == null || uris.isEmpty()) return;
        Link.Peer pc = l.computer();
        if (pc != null) {
            keepAwake(true);
            l.send(pc, uris, error -> {
                keepAwake(false);
                transfer.setVisibility(View.GONE);
                Ui.toast(error == null ? "به " + pc.alias + " ارسال شد ✓" : error);
            });
        } else chooseComputer(() -> sendToComputer(uris));
    }

    void chooseComputer(Runnable then) {
        Link l = Link.get();
        if (l == null) return;
        if (!Link.online()) {
            Ui.toast("گوشی به وای‌فای وصل نیست");
            return;
        }
        AlertDialog wait = Ui.ask(this, "جستجوی رایانه", "نگارخانهٔ ویندوز را باز کنید و به «انتقال نزدیک» بروید. گوشی و رایانه باید روی یک وای‌فای باشند.", null, null, "انصراف", null, null, null);
        l.search(() -> {
            if (!wait.isShowing()) return;
            wait.dismiss();
            List<Link.Peer> found = new ArrayList<>();
            for (Link.Peer p : l.peers.values()) if (p.computer) found.add(p);
            if (found.isEmpty()) {
                Ui.ask(this, "رایانه‌ای پیدا نشد", "«انتقال نزدیک» را در نگارخانهٔ ویندوز باز نگه دارید، VPN را موقتاً خاموش کنید و دوباره بزنید.",
                        "جستجوی دوباره", () -> chooseComputer(then), "بستن", null, null, null);
                return;
            }
            String[] names = new String[found.size()];
            for (int i = 0; i < names.length; i++) names[i] = found.get(i).alias + "   (کد " + found.get(i).code() + ")";
            new AlertDialog.Builder(this, android.R.style.Theme_DeviceDefault_Dialog_Alert).setTitle("کدام رایانه؟").setItems(names, (d, i) -> {
                Link.Peer p = found.get(i);
                Ui.ask(this, "اتصال به " + p.alias, "کد «" + p.code() + "» را با کدی که در «انتقال نزدیک» روی رایانه نوشته شده مقایسه کنید. اگر یکی است، وصل شوید؛ بعد از این، فایل‌های این رایانه بدون پرسش دریافت می‌شود.",
                        "یکی است، وصل شو", () -> {
                            Link.trust(p.fingerprint, p.alias);
                            home.peersChanged();
                            then.run();
                        }, "انصراف", null, null, null);
            }).show();
        });
    }

    @Override public void peersChanged() { home.peersChanged(); }

    @Override public void ask(String alias, String code, boolean verified, int files, long bytes, Consumer<Integer> answer) {
        if (isFinishing() || isDestroyed()) {
            answer.accept(0);
            return;
        }
        Ui.ask(this, "دریافت از " + alias, Ui.fa(files + " فایل، ") + Store.size(bytes) + (verified ? "\nکد فرستنده: " + code : "\nهویت فرستنده تأیید نشده است؛ فقط اگر منتظر این فایل هستید بپذیرید."),
                "پذیرفتن", () -> answer.accept(1), "رد کردن", () -> answer.accept(0),
                verified ? "پذیرفتن همیشگی" : null, () -> answer.accept(2));
    }

    @Override public void progress(String text, int percent) {
        transfer.setVisibility(View.VISIBLE);
        transferText.setText(Ui.fa(text + (percent > 0 ? "  " + percent + "٪" : "")));
        transferBar.setProgress(percent);
    }

    @Override public void received(List<Uri> files, String alias) {
        transfer.setVisibility(View.GONE);
        if (files.isEmpty()) {
            Ui.toast("چیزی دریافت نشد");
            return;
        }
        home.peersChanged();
        if (isFinishing() || isDestroyed()) return;
        String type = getContentResolver().getType(files.get(0));
        boolean picture = files.size() == 1 && type != null && type.startsWith("image/");
        if (picture) Ui.ask(this, "تصویر رسید ✓", "تصویری که از " + alias + " آمد در «Pictures/Negarkhaneh» ذخیره شد.",
                "والپیپر کن", () -> open(new WallpaperScreen(this, files.get(0))), "بستن", null, null, null);
        else Ui.toast(Ui.fa(files.size() + " فایل از " + alias + " رسید ✓"));
    }
}
