package ir.negarkhaneh.phone;

import android.app.Application;
import android.content.SharedPreferences;
import android.os.Handler;
import android.os.Looper;

import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;

/** Things every part shares: settings, one background pool and the main thread. */
public final class App extends Application {
    static App self;
    static final Handler MAIN = new Handler(Looper.getMainLooper());
    static final ExecutorService IO = Executors.newCachedThreadPool();

    @Override public void onCreate() {
        super.onCreate();
        self = this;
        Ui.init(this);
    }

    static SharedPreferences prefs() { return self.getSharedPreferences("app", MODE_PRIVATE); }

    static void ui(Runnable r) { MAIN.post(r); }
}
