package com.watchlist.tv;

import android.content.Context;
import android.content.SharedPreferences;

/** Remembers the episode that was opened in a streaming app, to ask later whether it was watched. */
final class PendingEpisode {
    /** A shorter visit was only a look. */
    static final long SHORTEST_VISIT_MS = 5 * 60_000L;
    static final long LONGEST_VISIT_MS = 12 * 60 * 60_000L;

    private PendingEpisode() {
    }

    static void save(Context context, String itemId, SeriesInfo.Episode episode) {
        preferences(context).edit()
                .putString("item", itemId)
                .putInt("season", episode.season)
                .putInt("number", episode.number)
                .putString("title", episode.title)
                .putLong("openedAt", System.currentTimeMillis())
                .apply();
    }

    /** The episode to ask about, or null. It is forgotten, so the question comes once. */
    static SeriesInfo.Episode take(Context context, String itemId) {
        SharedPreferences preferences = preferences(context);
        if (!itemId.equals(preferences.getString("item", null))) {
            return null;
        }
        boolean ask = isWorthAsking(System.currentTimeMillis() - preferences.getLong("openedAt", 0));
        SeriesInfo.Episode episode = new SeriesInfo.Episode(
                preferences.getInt("season", 0),
                preferences.getInt("number", 0),
                preferences.getString("title", ""),
                "",
                false);
        preferences.edit().clear().apply();
        return ask ? episode : null;
    }

    static boolean isWorthAsking(long visitMs) {
        return visitMs >= SHORTEST_VISIT_MS && visitMs <= LONGEST_VISIT_MS;
    }

    private static SharedPreferences preferences(Context context) {
        return context.getSharedPreferences("pending_episode", Context.MODE_PRIVATE);
    }
}
