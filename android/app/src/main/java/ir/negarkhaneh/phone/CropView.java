package ir.negarkhaneh.phone;

import android.annotation.SuppressLint;
import android.content.Context;
import android.graphics.Bitmap;
import android.graphics.Canvas;
import android.graphics.Matrix;
import android.graphics.Outline;
import android.graphics.Paint;
import android.view.GestureDetector;
import android.view.MotionEvent;
import android.view.ScaleGestureDetector;
import android.view.View;
import android.view.ViewOutlineProvider;

/** Wallpaper preview in the shape of the screen: drag to move, pinch to zoom, double-tap to start over. */
final class CropView extends View {
    private final Paint paint = new Paint(Paint.FILTER_BITMAP_FLAG | Paint.ANTI_ALIAS_FLAG);
    private final float ratio;
    private Bitmap bitmap;
    private float zoom = 1, x = .5f, y = .5f; // the point of the picture (0..1) in the middle of the view
    private int dim;

    private final ScaleGestureDetector pinch;
    private final GestureDetector drag;

    CropView(Context c, float heightToWidth) {
        super(c);
        ratio = heightToWidth;
        setContentDescription("پیش‌نمایش والپیپر");
        setClipToOutline(true);
        setOutlineProvider(new ViewOutlineProvider() {
            @Override public void getOutline(View v, Outline o) { o.setRoundRect(0, 0, v.getWidth(), v.getHeight(), Ui.dp(22)); }
        });
        pinch = new ScaleGestureDetector(c, new ScaleGestureDetector.SimpleOnScaleGestureListener() {
            @Override public boolean onScale(ScaleGestureDetector d) {
                zoom = Math.max(1, Math.min(6, zoom * d.getScaleFactor()));
                settle();
                return true;
            }
        });
        drag = new GestureDetector(c, new GestureDetector.SimpleOnGestureListener() {
            @Override public boolean onDown(MotionEvent e) { return true; }

            @Override public boolean onScroll(MotionEvent a, MotionEvent b, float dx, float dy) {
                if (bitmap == null) return false;
                float s = scale(getWidth(), getHeight());
                x += dx / (bitmap.getWidth() * s);
                y += dy / (bitmap.getHeight() * s);
                settle();
                return true;
            }

            @Override public boolean onDoubleTap(MotionEvent e) {
                zoom = 1;
                x = y = .5f;
                invalidate();
                return true;
            }
        });
    }

    void show(Bitmap b) {
        bitmap = b;
        zoom = 1;
        x = y = .5f;
        invalidate();
    }

    void dim(int alpha) {
        dim = alpha;
        invalidate();
    }

    boolean hasPicture() { return bitmap != null; }

    private float scale(int w, int h) { return Math.max((float) w / bitmap.getWidth(), (float) h / bitmap.getHeight()) * zoom; }

    /** Keeps the picture covering the whole view. */
    private void settle() {
        if (bitmap == null || getWidth() == 0) return;
        float s = scale(getWidth(), getHeight());
        float halfW = Math.min(.5f, getWidth() / (2 * bitmap.getWidth() * s)), halfH = Math.min(.5f, getHeight() / (2 * bitmap.getHeight() * s));
        x = Math.max(halfW, Math.min(1 - halfW, x));
        y = Math.max(halfH, Math.min(1 - halfH, y));
        invalidate();
    }

    private void paint(Canvas c, int w, int h) {
        float s = scale(w, h);
        Matrix m = new Matrix();
        m.setScale(s, s);
        m.postTranslate(w / 2f - x * bitmap.getWidth() * s, h / 2f - y * bitmap.getHeight() * s);
        c.drawBitmap(bitmap, m, paint);
        if (dim > 0) c.drawColor(dim << 24);
    }

    /** Exactly what is shown, at the size of the screen. */
    Bitmap export(int w, int h) {
        Bitmap out = Bitmap.createBitmap(w, h, Bitmap.Config.ARGB_8888);
        paint(new Canvas(out), w, h);
        return out;
    }

    @Override protected void onDraw(Canvas c) {
        c.drawColor(Ui.RAISED);
        if (bitmap != null) paint(c, getWidth(), getHeight());
    }

    @Override protected void onMeasure(int widthSpec, int heightSpec) {
        int w = MeasureSpec.getSize(widthSpec), h = Math.round(w * ratio);
        int limit = Math.round(getResources().getDisplayMetrics().heightPixels * .48f);
        if (h > limit) {
            h = limit;
            w = Math.round(h / ratio);
        }
        setMeasuredDimension(w, h);
    }

    @SuppressLint("ClickableViewAccessibility")
    @Override public boolean onTouchEvent(MotionEvent e) {
        if (e.getActionMasked() == MotionEvent.ACTION_DOWN && getParent() != null) getParent().requestDisallowInterceptTouchEvent(true);
        pinch.onTouchEvent(e);
        if (!pinch.isInProgress()) drag.onTouchEvent(e);
        return true;
    }
}
