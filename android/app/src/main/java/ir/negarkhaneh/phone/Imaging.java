package ir.negarkhaneh.phone;

import android.graphics.Bitmap;
import android.graphics.Canvas;
import android.graphics.Color;
import android.graphics.ImageDecoder;
import android.graphics.LinearGradient;
import android.graphics.Paint;
import android.graphics.Path;
import android.graphics.RadialGradient;
import android.graphics.Shader;
import android.graphics.pdf.PdfDocument;
import android.media.MediaMetadataRetriever;
import android.net.Uri;
import android.os.Build;

import androidx.annotation.OptIn;
import androidx.media3.common.MediaItem;
import androidx.media3.common.MimeTypes;
import androidx.media3.common.util.UnstableApi;
import androidx.media3.effect.Presentation;
import androidx.media3.transformer.Composition;
import androidx.media3.transformer.DefaultEncoderFactory;
import androidx.media3.transformer.EditedMediaItem;
import androidx.media3.transformer.Effects;
import androidx.media3.transformer.ExportException;
import androidx.media3.transformer.ExportResult;
import androidx.media3.transformer.ProgressHolder;
import androidx.media3.transformer.Transformer;
import androidx.media3.transformer.VideoEncoderSettings;

import com.google.common.collect.ImmutableList;

import java.io.File;
import java.io.IOException;
import java.util.Random;
import java.util.function.Consumer;
import java.util.function.IntConsumer;

/** Pictures and videos: decoding, compressing, converting and the built-in wallpaper designs. Everything stays on the phone. */
final class Imaging {
    private Imaging() { }

    /** Decodes any picture Android knows (HEIC and WebP included), the right way up, no larger than needed. */
    static Bitmap load(Uri uri, int maxSide) throws IOException {
        try {
            return ImageDecoder.decodeBitmap(ImageDecoder.createSource(App.self.getContentResolver(), uri), (decoder, info, source) -> {
                int w = info.getSize().getWidth(), h = info.getSize().getHeight();
                float scale = Math.min(1f, (float) maxSide / Math.max(w, h));
                if (scale < 1) decoder.setTargetSize(Math.max(1, Math.round(w * scale)), Math.max(1, Math.round(h * scale)));
                decoder.setAllocator(ImageDecoder.ALLOCATOR_SOFTWARE);
            });
        } catch (OutOfMemoryError e) {
            throw new IOException("picture too large");
        }
    }

    /** Longest side and quality for the three compression levels: light, balanced, smallest. */
    static final int[] SIDES = {4096, 2560, 1600}, QUALITY = {85, 76, 62};

    @SuppressWarnings("deprecation")
    static Bitmap.CompressFormat webp() {
        return Build.VERSION.SDK_INT >= 30 ? Bitmap.CompressFormat.WEBP_LOSSY : Bitmap.CompressFormat.WEBP;
    }

    static Bitmap onWhite(Bitmap b) {
        if (!b.hasAlpha()) return b;
        Bitmap flat = Bitmap.createBitmap(b.getWidth(), b.getHeight(), Bitmap.Config.ARGB_8888);
        Canvas c = new Canvas(flat);
        c.drawColor(Color.WHITE);
        c.drawBitmap(b, 0, 0, null);
        return flat;
    }

    /** One A4-wide page per picture. */
    static void addPage(PdfDocument pdf, Bitmap b, int number) {
        int w = 595, h = Math.max(1, Math.round(595f * b.getHeight() / b.getWidth()));
        PdfDocument.Page page = pdf.startPage(new PdfDocument.PageInfo.Builder(w, h, number).create());
        page.getCanvas().drawBitmap(b, null, new android.graphics.Rect(0, 0, w, h), new Paint(Paint.FILTER_BITMAP_FLAG));
        pdf.finishPage(page);
    }

    // ------------------------------------------------------------------ video

    /** A running hardware conversion. Must be used on the main thread. */
    @OptIn(markerClass = UnstableApi.class)
    static final class VideoJob {
        private Transformer transformer;
        private boolean ended;

        void cancel() {
            ended = true;
            if (transformer != null) transformer.cancel();
        }

        /**
         * @param height  wanted height of the short side; 0 keeps the size, -1 keeps only the sound (M4A)
         * @param bitrate video bits per second, 0 = choose automatically
         * @param done    null on success, otherwise a message
         */
        void start(Uri source, File target, int height, int bitrate, IntConsumer progress, Consumer<String> done) {
            try {
                EditedMediaItem.Builder item = new EditedMediaItem.Builder(MediaItem.fromUri(source));
                if (height < 0) item.setRemoveVideo(true);
                else if (height > 0)
                    item.setEffects(new Effects(ImmutableList.of(), ImmutableList.of(Presentation.createForHeight(height))));
                DefaultEncoderFactory.Builder encoder = new DefaultEncoderFactory.Builder(App.self);
                if (bitrate > 0) encoder.setRequestedVideoEncoderSettings(new VideoEncoderSettings.Builder().setBitrate(bitrate).build());
                transformer = new Transformer.Builder(App.self)
                        .setVideoMimeType(MimeTypes.VIDEO_H264)
                        .setAudioMimeType(MimeTypes.AUDIO_AAC)
                        .setEncoderFactory(encoder.build())
                        .addListener(new Transformer.Listener() {
                            @Override public void onCompleted(Composition composition, ExportResult result) {
                                if (ended) return;
                                ended = true;
                                done.accept(null);
                            }

                            @Override public void onError(Composition composition, ExportResult result, ExportException e) {
                                if (ended) return;
                                ended = true;
                                android.util.Log.w("Video", "export failed", e);
                                done.accept("این ویدیو روی این گوشی قابل تبدیل نیست.");
                            }
                        })
                        .build();
                transformer.start(item.build(), target.getPath());
                poll(progress);
            } catch (RuntimeException e) {
                android.util.Log.w("Video", "start failed", e);
                ended = true;
                done.accept("این ویدیو روی این گوشی قابل تبدیل نیست.");
            }
        }

        private void poll(IntConsumer progress) {
            if (ended) return;
            ProgressHolder holder = new ProgressHolder();
            if (transformer.getProgress(holder) == Transformer.PROGRESS_STATE_AVAILABLE) progress.accept(holder.progress);
            App.MAIN.postDelayed(() -> poll(progress), 300);
        }
    }

    /** {width, height as seen, bits per second, 1 when it has sound}; zeros when unreadable. */
    static int[] video(Uri uri) {
        MediaMetadataRetriever r = new MediaMetadataRetriever();
        try {
            r.setDataSource(App.self, uri);
            int w = number(r, MediaMetadataRetriever.METADATA_KEY_VIDEO_WIDTH), h = number(r, MediaMetadataRetriever.METADATA_KEY_VIDEO_HEIGHT);
            if (number(r, MediaMetadataRetriever.METADATA_KEY_VIDEO_ROTATION) % 180 != 0) { int t = w; w = h; h = t; }
            return new int[]{w, h, number(r, MediaMetadataRetriever.METADATA_KEY_BITRATE),
                    r.extractMetadata(MediaMetadataRetriever.METADATA_KEY_HAS_AUDIO) != null ? 1 : 0};
        } catch (RuntimeException e) {
            return new int[4];
        } finally {
            try { r.release(); } catch (IOException | RuntimeException e) { /* nothing left to free */ }
        }
    }

    private static int number(MediaMetadataRetriever r, int key) {
        String s = r.extractMetadata(key);
        try { return s == null ? 0 : Integer.parseInt(s); } catch (NumberFormatException e) { return 0; }
    }

    /** Output height so that the short side becomes {@code shortSide}; never larger than the source, always even. */
    static int heightFor(int w, int h, int shortSide) {
        if (w <= 0 || h <= 0 || Math.min(w, h) <= shortSide) return 0;
        return Math.round((float) h * shortSide / Math.min(w, h) / 2) * 2;
    }

    // ------------------------------------------------------------------ wallpaper designs

    static final String[] DESIGN_NAMES = {"شمسهٔ فیروزه‌ای", "کویر", "شب کاشان", "انار", "جنگل", "یاس", "برنج", "خاکستری"};
    private static final int[][] PALETTES = {
            {0xFF05293A, 0xFF0F766E, 0xFF5EEAD4, 0xFFE9C46A}, {0xFF3B1D0F, 0xFFB45309, 0xFFFCD9A0, 0xFF7C2D12},
            {0xFF050B20, 0xFF1E3A8A, 0xFF93C5FD, 0xFFE9C46A}, {0xFF2A0612, 0xFF9F1239, 0xFFFDA4AF, 0xFFF4C27A},
            {0xFF04180F, 0xFF166534, 0xFFA7F3D0, 0xFFD9B45B}, {0xFF1B0F33, 0xFF6D28D9, 0xFFDDD6FE, 0xFFF0ABFC},
            {0xFF14100A, 0xFF7A5A1E, 0xFFF2D48A, 0xFFC08A2E}, {0xFF0B0F14, 0xFF374151, 0xFFE5E7EB, 0xFF94A3B8}};

    /** Drawn, not stored: razor sharp on every screen and it adds nothing to the size of the app. */
    static Bitmap design(int index, int w, int h) {
        int[] p = PALETTES[index % PALETTES.length];
        Bitmap b = Bitmap.createBitmap(w, h, Bitmap.Config.ARGB_8888);
        Canvas c = new Canvas(b);
        Paint paint = new Paint(Paint.ANTI_ALIAS_FLAG | Paint.DITHER_FLAG);
        paint.setShader(new LinearGradient(0, 0, w * .4f, h, p[1], p[0], Shader.TileMode.CLAMP));
        c.drawRect(0, 0, w, h, paint);
        paint.setShader(new RadialGradient(w * .78f, h * .2f, h * .5f, (p[2] & 0xFFFFFF) | 0x70000000, p[2] & 0xFFFFFF, Shader.TileMode.CLAMP));
        c.drawRect(0, 0, w, h, paint);
        paint.setShader(null);
        if (index % 2 == 0) tiles(c, paint, w, h, p);
        else dunes(c, paint, w, h, p, index);
        return b;
    }

    /** Eight-pointed stars, as on Persian tiles, fading towards the top where the clock is. */
    private static void tiles(Canvas c, Paint paint, int w, int h, int[] p) {
        float step = w / 4f;
        paint.setStyle(Paint.Style.STROKE);
        for (int row = 0; row * step < h + step; row++)
            for (int col = 0; col <= 4; col++) {
                float x = col * step, y = row * step;
                int alpha = Math.round(120 * Math.min(1, y / h));
                paint.setStrokeWidth(w / 360f);
                paint.setColor((p[2] & 0xFFFFFF) | alpha << 24);
                c.drawPath(star(x, y, step * .46f, .765f), paint);
                paint.setColor((p[3] & 0xFFFFFF) | alpha << 24);
                c.drawPath(star(x, y, step * .24f, .765f), paint);
                c.drawPath(star(x + step / 2, y + step / 2, step * .17f, .6f), paint);
            }
        paint.setStyle(Paint.Style.FILL);
    }

    private static Path star(float x, float y, float r, float inner) {
        Path path = new Path();
        for (int i = 0; i < 16; i++) {
            double a = Math.PI * i / 8;
            float d = i % 2 == 0 ? r : r * inner, px = x + (float) Math.cos(a) * d, py = y + (float) Math.sin(a) * d;
            if (i == 0) path.moveTo(px, py);
            else path.lineTo(px, py);
        }
        path.close();
        return path;
    }

    private static void dunes(Canvas c, Paint paint, int w, int h, int[] p, int seed) {
        Random random = new Random(seed * 31L);
        for (int layer = 0; layer < 5; layer++) {
            float base = h * (.48f + layer * .11f), wave = h * .05f, shift = random.nextFloat() * 6;
            Path path = new Path();
            path.moveTo(0, h);
            for (int x = 0; x <= w; x += Math.max(1, w / 120)) {
                double t = (double) x / w;
                path.lineTo(x, base + (float) (Math.sin(t * 3.2 + shift) * wave + Math.sin(t * 6.1 + shift * 2) * wave * .35));
            }
            path.lineTo(w, h);
            path.close();
            float mix = layer / 5f;
            int top = blend(p[3], p[0], .25f + mix * .6f);
            paint.setShader(new LinearGradient(0, base - wave, w * .3f, h, top, blend(top, p[0], .7f), Shader.TileMode.CLAMP));
            c.drawPath(path, paint);
        }
        paint.setShader(null);
    }

    static int blend(int a, int b, float t) {
        return Color.rgb(Math.round(Color.red(a) + (Color.red(b) - Color.red(a)) * t),
                Math.round(Color.green(a) + (Color.green(b) - Color.green(a)) * t),
                Math.round(Color.blue(a) + (Color.blue(b) - Color.blue(a)) * t));
    }
}
