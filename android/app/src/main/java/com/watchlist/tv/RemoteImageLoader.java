package com.watchlist.tv;

import android.graphics.Bitmap;
import android.graphics.BitmapFactory;
import android.os.Handler;
import android.os.Looper;
import android.util.LruCache;
import android.widget.ImageView;
import java.io.ByteArrayOutputStream;
import java.io.InputStream;
import java.net.HttpURLConnection;
import java.net.URL;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.LinkedBlockingDeque;
import java.util.concurrent.RejectedExecutionException;
import java.util.concurrent.ThreadPoolExecutor;
import java.util.concurrent.TimeUnit;

/** Loads images scaled to the size on screen. A view that was reused keeps only its newest image. */
final class RemoteImageLoader {
    private static final LruCache<String, Bitmap> CACHE =
            new LruCache<>((int) (Runtime.getRuntime().maxMemory() / 1024 / 5)) {
                @Override
                protected int sizeOf(String key, Bitmap bitmap) {
                    return bitmap.getByteCount() / 1024;
                }
            };

    /** Newest request first: that is what the user is looking at. */
    private final ExecutorService executor = new ThreadPoolExecutor(
            6, 6, 0, TimeUnit.SECONDS,
            new LinkedBlockingDeque<>() {
                @Override
                public boolean offer(Runnable work) {
                    return offerFirst(work);
                }
            });
    private final Handler mainHandler = new Handler(Looper.getMainLooper());
    private volatile boolean closed;
    private volatile int generation;

    /** Shows the image, or leaves the view empty when there is none. */
    void load(ImageView view, String url, int widthPx, Runnable onLoaded) {
        String key = url + "@" + widthPx;
        view.setTag(key);
        Bitmap cached = CACHE.get(key);
        view.animate().cancel();
        view.setAlpha(1f);
        view.setImageBitmap(cached);
        if (cached != null) {
            if (onLoaded != null) {
                onLoaded.run();
            }
            return;
        }
        if (url == null || url.isEmpty() || widthPx <= 0) {
            return;
        }

        int requested = generation;
        try {
            executor.execute(() -> {
                if (closed || requested != generation || !key.equals(view.getTag())) {
                    return;
                }
                Bitmap bitmap = fetch(url, widthPx);
                if (bitmap == null) {
                    return;
                }
                CACHE.put(key, bitmap);
                mainHandler.post(() -> {
                    if (!closed && key.equals(view.getTag())) {
                        view.setImageBitmap(bitmap);
                        view.setAlpha(0f);
                        view.animate().alpha(1f).setDuration(150).start();
                        if (onLoaded != null) {
                            onLoaded.run();
                        }
                    }
                });
            });
        } catch (RejectedExecutionException ignored) {
            // The owning Activity is tearing down.
        }
    }

    /** Drops waiting requests for a screen that is no longer shown. */
    void forgetPending() {
        generation++;
    }

    void close() {
        closed = true;
        executor.shutdownNow();
    }

    private static Bitmap fetch(String url, int widthPx) {
        try {
            HttpURLConnection connection = (HttpURLConnection) new URL(url).openConnection();
            connection.setConnectTimeout(5000);
            connection.setReadTimeout(10000);
            try (InputStream stream = connection.getInputStream()) {
                return decode(readAll(stream), widthPx);
            } finally {
                connection.disconnect();
            }
        } catch (Exception | OutOfMemoryError failure) {
            return null;
        }
    }

    private static Bitmap decode(byte[] data, int widthPx) {
        BitmapFactory.Options options = new BitmapFactory.Options();
        options.inJustDecodeBounds = true;
        BitmapFactory.decodeByteArray(data, 0, data.length, options);
        options.inJustDecodeBounds = false;
        options.inPreferredConfig = Bitmap.Config.RGB_565;
        options.inSampleSize = 1;
        while (options.outWidth / (options.inSampleSize * 2) >= widthPx) {
            options.inSampleSize *= 2;
        }
        Bitmap bitmap = BitmapFactory.decodeByteArray(data, 0, data.length, options);
        if (bitmap == null || bitmap.getWidth() <= widthPx) {
            return bitmap;
        }
        return Bitmap.createScaledBitmap(
                bitmap, widthPx, Math.max(1, bitmap.getHeight() * widthPx / bitmap.getWidth()), true);
    }

    private static byte[] readAll(InputStream stream) throws java.io.IOException {
        ByteArrayOutputStream output = new ByteArrayOutputStream();
        byte[] buffer = new byte[16384];
        int read;
        while ((read = stream.read(buffer)) != -1) {
            output.write(buffer, 0, read);
        }
        return output.toByteArray();
    }
}
