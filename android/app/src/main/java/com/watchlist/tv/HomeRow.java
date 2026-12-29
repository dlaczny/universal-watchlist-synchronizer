package com.watchlist.tv;

import android.annotation.TargetApi;
import android.content.ContentResolver;
import android.content.ContentUris;
import android.content.ContentValues;
import android.content.Context;
import android.content.Intent;
import android.database.Cursor;
import android.graphics.Bitmap;
import android.graphics.Canvas;
import android.graphics.drawable.Drawable;
import android.media.tv.TvContract;
import android.net.Uri;
import android.os.Build;
import android.provider.BaseColumns;
import android.util.Log;
import java.io.IOException;
import java.io.OutputStream;
import java.text.ParseException;
import java.text.SimpleDateFormat;
import java.util.ArrayList;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.TimeZone;
import java.util.TreeMap;

/**
 * Rows with next episodes and with titles new in Plex, for the TV home screen. The Google TV home
 * screen does not show them; launchers that support app channels do.
 */
@TargetApi(Build.VERSION_CODES.O)
final class HomeRow {
    static final int LIMIT = 15;

    private static final String NEXT = "next";
    private static final String RECENT = "recent";

    private static final String IMAGE_PATH = "/api/images/tmdb/";

    private HomeRow() {
    }

    static boolean isSupported(Context context) {
        return Build.VERSION.SDK_INT >= Build.VERSION_CODES.O && ExternalAppLauncher.isTelevision(context);
    }

    /** Series in progress whose next episode can be watched now, the one watched last first. */
    static List<WatchlistItem> choose(List<WatchlistItem> items) {
        List<WatchlistItem> chosen = new ArrayList<>();
        for (WatchlistItem item : Catalog.filter(items, Catalog.SERIES_CONTINUE)) {
            if (chosen.size() < LIMIT && item.series().next != null && !Catalog.services(item).isEmpty()) {
                chosen.add(item);
            }
        }
        return chosen;
    }

    /** Films and series that Plex got last, as in the app. */
    static List<WatchlistItem> recent(List<WatchlistItem> items) {
        List<WatchlistItem> found = Catalog.filter(items, Catalog.FILTER_RECENT);
        return found.subList(0, Math.min(LIMIT, found.size()));
    }

    /** The launcher loads pictures itself and may refuse the plain HTTP address of the home server. */
    static String publicImageUrl(String url) {
        int index = url == null ? -1 : url.indexOf(IMAGE_PATH);
        return index < 0 ? url : "https://image.tmdb.org/t/p/" + url.substring(index + IMAGE_PATH.length());
    }

    static long time(String isoTime) {
        if (isoTime.length() < 19) {
            return 0;
        }
        SimpleDateFormat format = new SimpleDateFormat("yyyy-MM-dd'T'HH:mm:ss", Locale.US);
        format.setTimeZone(TimeZone.getTimeZone("UTC"));
        try {
            return format.parse(isoTime.substring(0, 19)).getTime();
        } catch (ParseException exception) {
            return 0;
        }
    }

    /** Makes both rows match the titles. Call it outside the main thread. */
    static void update(Context context, List<WatchlistItem> items) {
        if (!isSupported(context)) {
            return;
        }
        try {
            ContentResolver resolver = context.getContentResolver();
            leaveWatchNext(resolver);
            show(context, resolver, NEXT, R.string.home_row_next, choose(items));
            show(context, resolver, RECENT, R.string.home_row_recent, recent(items));
        } catch (RuntimeException exception) {
            // Some TVs have no such rows. The app works without them.
            Log.w("HomeRow", "The home screen rows were not updated", exception);
        }
    }

    /** Versions before 0.15.0 put the next episodes among those of the streaming apps. */
    private static void leaveWatchNext(ContentResolver resolver) {
        for (Long program : ids(resolver, TvContract.WatchNextPrograms.CONTENT_URI, null).values()) {
            resolver.delete(TvContract.buildWatchNextProgramUri(program), null, null);
        }
    }

    private static void show(
            Context context, ContentResolver resolver, String row, int title, List<WatchlistItem> chosen) {
        long channel = channel(context, resolver, row, context.getString(title));
        Map<String, Long> shown = ids(resolver, TvContract.PreviewPrograms.CONTENT_URI, channel);
        List<String> keys = new ArrayList<>();
        for (WatchlistItem item : chosen) {
            keys.add(key(row, item));
        }
        boolean same = keys.equals(new ArrayList<>(shown.keySet()));
        if (!same) {
            // Launchers may order the row by the program IDs, so a changed row is written again.
            for (Long program : shown.values()) {
                resolver.delete(TvContract.buildPreviewProgramUri(program), null, null);
            }
        }
        for (int index = 0; index < chosen.size(); index++) {
            ContentValues values = values(context, row, chosen.get(index));
            values.put(TvContract.PreviewPrograms.COLUMN_CHANNEL_ID, channel);
            values.put(TvContract.PreviewPrograms.COLUMN_WEIGHT, chosen.size() - index);
            if (same) {
                Uri program = TvContract.buildPreviewProgramUri(shown.get(keys.get(index)));
                resolver.update(program, values, null, null);
            } else {
                resolver.insert(TvContract.PreviewPrograms.CONTENT_URI, values);
            }
        }
    }

    /** IDs of this app's programs by their keys, in the order in which they were added. */
    private static Map<String, Long> ids(ContentResolver resolver, Uri uri, Long channel) {
        Map<Long, String> keys = new TreeMap<>();
        String[] columns = channel == null
                ? new String[] {BaseColumns._ID, TvContract.PreviewPrograms.COLUMN_INTERNAL_PROVIDER_ID}
                : new String[] {
                        BaseColumns._ID,
                        TvContract.PreviewPrograms.COLUMN_INTERNAL_PROVIDER_ID,
                        TvContract.PreviewPrograms.COLUMN_CHANNEL_ID};
        try (Cursor cursor = resolver.query(uri, columns, null, null, null)) {
            while (cursor != null && cursor.moveToNext()) {
                if (channel == null || cursor.getLong(2) == channel) {
                    keys.put(cursor.getLong(0), cursor.getString(1));
                }
            }
        }
        Map<String, Long> ids = new LinkedHashMap<>();
        for (Map.Entry<Long, String> entry : keys.entrySet()) {
            ids.put(entry.getValue(), entry.getKey());
        }
        return ids;
    }

    private static long channel(Context context, ContentResolver resolver, String row, String title) {
        ContentValues values = new ContentValues();
        values.put(TvContract.Channels.COLUMN_TYPE, TvContract.Channels.TYPE_PREVIEW);
        values.put(TvContract.Channels.COLUMN_DISPLAY_NAME, title);
        values.put(TvContract.Channels.COLUMN_INTERNAL_PROVIDER_ID, row);
        values.put(TvContract.Channels.COLUMN_APP_LINK_INTENT_URI,
                new Intent(context, MainActivity.class).toUri(Intent.URI_INTENT_SCHEME));
        try (Cursor cursor = resolver.query(
                TvContract.Channels.CONTENT_URI,
                new String[] {BaseColumns._ID, TvContract.Channels.COLUMN_INTERNAL_PROVIDER_ID},
                null, null, null)) {
            while (cursor != null && cursor.moveToNext()) {
                if (row.equals(cursor.getString(1))) {
                    long id = cursor.getLong(0);
                    resolver.update(TvContract.buildChannelUri(id), values, null, null);
                    return id;
                }
            }
        }
        long id = ContentUris.parseId(resolver.insert(TvContract.Channels.CONTENT_URI, values));
        writeLogo(context, resolver, id);
        return id;
    }

    private static void writeLogo(Context context, ContentResolver resolver, long channel) {
        int size = Ui.dp(context, 80);
        Bitmap bitmap = Bitmap.createBitmap(size, size, Bitmap.Config.ARGB_8888);
        Drawable icon = context.getDrawable(R.drawable.ic_launcher);
        icon.setBounds(0, 0, size, size);
        icon.draw(new Canvas(bitmap));
        try (OutputStream output = resolver.openOutputStream(TvContract.buildChannelLogoUri(channel))) {
            bitmap.compress(Bitmap.CompressFormat.PNG, 100, output);
        } catch (IOException ignored) {
            // The row works without a logo.
        }
    }

    /** A new episode is a new program; a film stays the same one. */
    private static String key(String row, WatchlistItem item) {
        return NEXT.equals(row) ? item.id() + "/" + item.series().next.code() : item.id();
    }

    private static ContentValues values(Context context, String row, WatchlistItem item) {
        String image = publicImageUrl(item.backdropUrl() == null ? item.posterUrl() : item.backdropUrl());
        ContentValues values = new ContentValues();
        values.put(TvContract.PreviewPrograms.COLUMN_INTERNAL_PROVIDER_ID, key(row, item));
        values.put(TvContract.PreviewPrograms.COLUMN_TITLE, item.title());
        values.put(TvContract.PreviewPrograms.COLUMN_SHORT_DESCRIPTION, item.overview());
        if (NEXT.equals(row)) {
            SeriesInfo.Episode next = item.series().next;
            values.put(TvContract.PreviewPrograms.COLUMN_TYPE, TvContract.PreviewPrograms.TYPE_TV_EPISODE);
            values.put(TvContract.PreviewPrograms.COLUMN_SEASON_DISPLAY_NUMBER, Integer.toString(next.season));
            values.put(TvContract.PreviewPrograms.COLUMN_EPISODE_DISPLAY_NUMBER, Integer.toString(next.number));
            values.put(TvContract.PreviewPrograms.COLUMN_EPISODE_TITLE, next.title);
        } else {
            values.put(TvContract.PreviewPrograms.COLUMN_TYPE, item.series() == null
                    ? TvContract.PreviewPrograms.TYPE_MOVIE
                    : TvContract.PreviewPrograms.TYPE_TV_SERIES);
            if (item.year() != null) {
                values.put(TvContract.PreviewPrograms.COLUMN_RELEASE_DATE, Integer.toString(item.year()));
            }
        }
        if (image != null) {
            values.put(TvContract.PreviewPrograms.COLUMN_POSTER_ART_URI, image);
        }
        values.put(TvContract.PreviewPrograms.COLUMN_POSTER_ART_ASPECT_RATIO, item.backdropUrl() == null
                ? TvContract.PreviewPrograms.ASPECT_RATIO_2_3
                : TvContract.PreviewPrograms.ASPECT_RATIO_16_9);
        Uri open = Uri.parse(new Intent(context, MainActivity.class)
                .setAction(Intent.ACTION_VIEW)
                .putExtra(MainActivity.EXTRA_OPEN_ID, item.id())
                .toUri(Intent.URI_INTENT_SCHEME));
        values.put(TvContract.PreviewPrograms.COLUMN_INTENT_URI, open.toString());
        return values;
    }
}
