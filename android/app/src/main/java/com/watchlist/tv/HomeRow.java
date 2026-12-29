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
import java.util.HashMap;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.TimeZone;
import java.util.TreeMap;
import org.json.JSONException;

/**
 * Rows with next episodes and with titles new in Plex, for the TV home screen, and titles stopped in
 * Plex in the system "continue watching" row. The Google TV home screen does not show them; launchers
 * that support app channels do.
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

    /** Films and episodes to finish that the app has a page for, by their keys. */
    static Map<String, Started> started(List<WatchlistItem> items, List<StartedTitle> titles) {
        Map<String, WatchlistItem> known = new HashMap<>();
        for (WatchlistItem item : items) {
            known.putIfAbsent(Cleanup.key(item), item);
        }
        Map<String, Started> started = new LinkedHashMap<>();
        for (StartedTitle title : titles) {
            WatchlistItem item = known.get(title.key());
            if (item != null) {
                String key = title.isEpisode() ? item.id() + "/S" + title.season + "E" + title.episode : item.id();
                started.put(key, new Started(item, title));
            }
        }
        return started;
    }

    static final class Started {
        final WatchlistItem item;
        final StartedTitle title;

        private Started(WatchlistItem item, StartedTitle title) {
            this.item = item;
            this.title = title;
        }
    }

    /** Makes the rows match the titles. Call it outside the main thread. */
    static void update(Context context, WatchlistApiClient client, List<WatchlistItem> items) {
        if (!isSupported(context)) {
            return;
        }
        try {
            ContentResolver resolver = context.getContentResolver();
            show(context, resolver, NEXT, R.string.home_row_next, choose(items));
            show(context, resolver, RECENT, R.string.home_row_recent, recent(items));
            continueWatching(context, resolver, started(items, client.getStarted()));
        } catch (IOException | JSONException | RuntimeException exception) {
            // Some TVs have no such rows. The app works without them.
            Log.w("HomeRow", "The home screen rows were not updated", exception);
        }
    }

    /** Puts the started titles among those of the streaming apps. The row orders them by the last playback. */
    private static void continueWatching(Context context, ContentResolver resolver, Map<String, Started> started) {
        Map<String, Started> missing = new LinkedHashMap<>(started);
        try (Cursor cursor = resolver.query(
                TvContract.WatchNextPrograms.CONTENT_URI,
                new String[] {
                        BaseColumns._ID,
                        TvContract.WatchNextPrograms.COLUMN_INTERNAL_PROVIDER_ID,
                        TvContract.WatchNextPrograms.COLUMN_BROWSABLE,
                        TvContract.WatchNextPrograms.COLUMN_LAST_ENGAGEMENT_TIME_UTC_MILLIS},
                null, null, null)) {
            while (cursor != null && cursor.moveToNext()) {
                Uri program = TvContract.buildWatchNextProgramUri(cursor.getLong(0));
                String key = cursor.getString(1);
                Started title = missing.get(key);
                boolean removedByUser = cursor.getInt(2) == 0;
                if (title == null || removedByUser && title.title.playedAt > cursor.getLong(3)) {
                    resolver.delete(program, null, null);
                    continue;
                }
                // A title that the user took off the row comes back only after it is played again.
                missing.remove(key);
                if (!removedByUser) {
                    resolver.update(program, continueValues(context, key, title), null, null);
                }
            }
        }
        for (Map.Entry<String, Started> entry : missing.entrySet()) {
            resolver.insert(TvContract.WatchNextPrograms.CONTENT_URI,
                    continueValues(context, entry.getKey(), entry.getValue()));
        }
    }

    private static ContentValues continueValues(Context context, String key, Started started) {
        StartedTitle title = started.title;
        ContentValues values = itemValues(context, key, started.item);
        if (title.isEpisode()) {
            putEpisode(values, title.season, title.episode, title.episodeTitle);
        }
        values.put(TvContract.WatchNextPrograms.COLUMN_WATCH_NEXT_TYPE,
                TvContract.WatchNextPrograms.WATCH_NEXT_TYPE_CONTINUE);
        values.put(TvContract.WatchNextPrograms.COLUMN_LAST_ENGAGEMENT_TIME_UTC_MILLIS, title.playedAt);
        values.put(TvContract.WatchNextPrograms.COLUMN_LAST_PLAYBACK_POSITION_MILLIS, title.positionMs);
        values.put(TvContract.WatchNextPrograms.COLUMN_DURATION_MILLIS, title.durationMs);
        return values;
    }

    private static void show(
            Context context, ContentResolver resolver, String row, int title, List<WatchlistItem> chosen) {
        long channel = channel(context, resolver, row, context.getString(title));
        Map<String, Long> shown = ids(resolver, channel);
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

    /** IDs of the row's programs by their keys, in the order in which they were added. */
    private static Map<String, Long> ids(ContentResolver resolver, long channel) {
        Map<Long, String> keys = new TreeMap<>();
        try (Cursor cursor = resolver.query(
                TvContract.PreviewPrograms.CONTENT_URI,
                new String[] {
                        BaseColumns._ID,
                        TvContract.PreviewPrograms.COLUMN_INTERNAL_PROVIDER_ID,
                        TvContract.PreviewPrograms.COLUMN_CHANNEL_ID},
                null, null, null)) {
            while (cursor != null && cursor.moveToNext()) {
                if (cursor.getLong(2) == channel) {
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
                    // The app icon may have changed since the row was added.
                    writeLogo(context, resolver, id);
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
        ContentValues values = itemValues(context, key(row, item), item);
        if (NEXT.equals(row)) {
            SeriesInfo.Episode next = item.series().next;
            putEpisode(values, next.season, next.number, next.title);
        }
        return values;
    }

    private static void putEpisode(ContentValues values, int season, int episode, String title) {
        values.put(TvContract.PreviewPrograms.COLUMN_TYPE, TvContract.PreviewPrograms.TYPE_TV_EPISODE);
        values.put(TvContract.PreviewPrograms.COLUMN_SEASON_DISPLAY_NUMBER, Integer.toString(season));
        values.put(TvContract.PreviewPrograms.COLUMN_EPISODE_DISPLAY_NUMBER, Integer.toString(episode));
        values.put(TvContract.PreviewPrograms.COLUMN_EPISODE_TITLE, title);
    }

    private static ContentValues itemValues(Context context, String key, WatchlistItem item) {
        String image = publicImageUrl(item.backdropUrl() == null ? item.posterUrl() : item.backdropUrl());
        ContentValues values = new ContentValues();
        values.put(TvContract.PreviewPrograms.COLUMN_INTERNAL_PROVIDER_ID, key);
        values.put(TvContract.PreviewPrograms.COLUMN_TITLE, item.title());
        values.put(TvContract.PreviewPrograms.COLUMN_SHORT_DESCRIPTION, item.overview());
        values.put(TvContract.PreviewPrograms.COLUMN_TYPE, item.series() == null
                ? TvContract.PreviewPrograms.TYPE_MOVIE
                : TvContract.PreviewPrograms.TYPE_TV_SERIES);
        if (item.year() != null) {
            values.put(TvContract.PreviewPrograms.COLUMN_RELEASE_DATE, Integer.toString(item.year()));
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
