package com.watchlist.tv;

import android.annotation.TargetApi;
import android.content.ContentResolver;
import android.content.ContentValues;
import android.content.Context;
import android.content.Intent;
import android.database.Cursor;
import android.media.tv.TvContract;
import android.net.Uri;
import android.os.Build;
import java.text.ParseException;
import java.text.SimpleDateFormat;
import java.util.ArrayList;
import java.util.HashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.TimeZone;

/** Next episodes in the "continue watching" row of the TV home screen. */
@TargetApi(Build.VERSION_CODES.O)
final class HomeRow {
    static final int LIMIT = 10;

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

    /** Makes the row match the titles. Call it outside the main thread. */
    static void update(Context context, List<WatchlistItem> items) {
        if (!isSupported(context)) {
            return;
        }
        try {
            replace(context, choose(items));
        } catch (RuntimeException ignored) {
            // Some TVs have no such row. The app works without it.
        }
    }

    private static void replace(Context context, List<WatchlistItem> chosen) {
        ContentResolver resolver = context.getContentResolver();
        Map<String, Long> shown = new HashMap<>();
        List<String> hidden = new ArrayList<>();
        try (Cursor cursor = resolver.query(
                TvContract.WatchNextPrograms.CONTENT_URI,
                new String[] {
                        TvContract.WatchNextPrograms._ID,
                        TvContract.WatchNextPrograms.COLUMN_INTERNAL_PROVIDER_ID,
                        TvContract.WatchNextPrograms.COLUMN_BROWSABLE},
                null, null, null)) {
            while (cursor != null && cursor.moveToNext()) {
                shown.put(cursor.getString(1), cursor.getLong(0));
                if (cursor.getInt(2) == 0) {
                    hidden.add(cursor.getString(1));
                }
            }
        }

        for (WatchlistItem item : chosen) {
            String key = item.id() + "/" + item.series().next.code();
            Long row = shown.remove(key);
            if (hidden.contains(key)) {
                // Removed from the row with the remote. The next episode brings the series back.
                continue;
            }
            ContentValues values = values(context, item, key);
            if (row == null) {
                resolver.insert(TvContract.WatchNextPrograms.CONTENT_URI, values);
            } else {
                resolver.update(TvContract.buildWatchNextProgramUri(row), values, null, null);
            }
        }
        for (Long row : shown.values()) {
            resolver.delete(TvContract.buildWatchNextProgramUri(row), null, null);
        }
    }

    private static ContentValues values(Context context, WatchlistItem item, String key) {
        SeriesInfo.Episode next = item.series().next;
        String image = publicImageUrl(item.backdropUrl() == null ? item.posterUrl() : item.backdropUrl());
        ContentValues values = new ContentValues();
        values.put(TvContract.WatchNextPrograms.COLUMN_INTERNAL_PROVIDER_ID, key);
        values.put(TvContract.WatchNextPrograms.COLUMN_TYPE, TvContract.WatchNextPrograms.TYPE_TV_EPISODE);
        values.put(TvContract.WatchNextPrograms.COLUMN_WATCH_NEXT_TYPE,
                TvContract.WatchNextPrograms.WATCH_NEXT_TYPE_NEXT);
        values.put(TvContract.WatchNextPrograms.COLUMN_LAST_ENGAGEMENT_TIME_UTC_MILLIS,
                time(item.series().lastWatchedAt));
        values.put(TvContract.WatchNextPrograms.COLUMN_TITLE, item.title());
        values.put(TvContract.WatchNextPrograms.COLUMN_SEASON_DISPLAY_NUMBER, Integer.toString(next.season));
        values.put(TvContract.WatchNextPrograms.COLUMN_EPISODE_DISPLAY_NUMBER, Integer.toString(next.number));
        values.put(TvContract.WatchNextPrograms.COLUMN_EPISODE_TITLE, next.title);
        values.put(TvContract.WatchNextPrograms.COLUMN_SHORT_DESCRIPTION, item.overview());
        if (image != null) {
            values.put(TvContract.WatchNextPrograms.COLUMN_POSTER_ART_URI, image);
        }
        values.put(TvContract.WatchNextPrograms.COLUMN_POSTER_ART_ASPECT_RATIO, item.backdropUrl() == null
                ? TvContract.WatchNextPrograms.ASPECT_RATIO_2_3
                : TvContract.WatchNextPrograms.ASPECT_RATIO_16_9);
        Uri open = Uri.parse(new Intent(context, MainActivity.class)
                .setAction(Intent.ACTION_VIEW)
                .putExtra(MainActivity.EXTRA_OPEN_ID, item.id())
                .toUri(Intent.URI_INTENT_SCHEME));
        values.put(TvContract.WatchNextPrograms.COLUMN_INTENT_URI, open.toString());
        return values;
    }
}
