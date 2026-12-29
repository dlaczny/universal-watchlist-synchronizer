package com.watchlist.tv;

import java.util.ArrayList;
import java.util.HashMap;
import java.util.HashSet;
import java.util.List;
import java.util.Map;
import java.util.Set;
import org.json.JSONArray;
import org.json.JSONException;
import org.json.JSONObject;

/** Titles whose files the server deletes soon, and titles that the user keeps. */
final class Cleanup {
    static final Cleanup NONE = new Cleanup();

    /** One entry for each movie or series, the first to be deleted at the front. */
    final List<WatchlistItem> items = new ArrayList<>();
    private final Set<String> kept = new HashSet<>();
    private final Map<String, String> removeAt = new HashMap<>();

    /** Whether the server deletes anything. Without that nothing can be put on the shelf. */
    boolean enabled;

    private Cleanup() {
    }

    static Cleanup parse(String json, String baseUrl) throws JSONException {
        JSONObject object = new JSONObject(json);
        Cleanup cleanup = new Cleanup();
        cleanup.enabled = object.optBoolean("enabled");
        JSONArray keys = object.getJSONArray("kept");
        for (int index = 0; index < keys.length(); index++) {
            cleanup.kept.add(keys.getString(index));
        }
        JSONArray scheduled = object.getJSONArray("scheduled");
        JSONArray items = new JSONArray();
        for (int index = 0; index < scheduled.length(); index++) {
            JSONObject title = scheduled.getJSONObject(index);
            String key = title.getString("keepKey");
            String time = title.getString("removeAt");
            String earlier = cleanup.removeAt.get(key);
            if (earlier == null && !title.isNull("item")) {
                items.put(title.getJSONObject("item"));
            }
            // Every time is in UTC and has the same format, so the text can be compared.
            if (earlier == null || time.compareTo(earlier) < 0) {
                cleanup.removeAt.put(key, time);
            }
        }
        cleanup.items.addAll(WatchlistApiClient.parseItems(items.toString(), baseUrl));
        return cleanup;
    }

    /** What "Keep" marks: a movie or a whole series. Null when the title cannot be marked. */
    static String key(WatchlistItem item) {
        Integer tmdbId = tmdbId(item);
        return tmdbId == null ? null : (item.series() == null ? "movie:" : "series:") + tmdbId;
    }

    static Integer tmdbId(WatchlistItem item) {
        return item.series() == null ? item.facts().tmdbId : Integer.valueOf(item.series().tmdbId);
    }

    /** A kept series can still have single files on the shelf, and "Keep" takes them back. */
    boolean isKept(WatchlistItem item) {
        return kept.contains(key(item)) && !removeAt.containsKey(key(item));
    }

    /** When the title is deleted, in milliseconds, or zero when it is not going to be. */
    long removeAt(WatchlistItem item) {
        String time = removeAt.get(key(item));
        return time == null ? 0 : HomeRow.time(time);
    }

    void setKept(WatchlistItem item, boolean keep) {
        if (keep) {
            kept.add(key(item));
            removeAt.remove(key(item));
        } else {
            kept.remove(key(item));
        }
    }
}
