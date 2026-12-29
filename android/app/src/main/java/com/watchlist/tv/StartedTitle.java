package com.watchlist.tv;

import java.util.ArrayList;
import java.util.List;
import org.json.JSONArray;
import org.json.JSONException;
import org.json.JSONObject;

/** A film or an episode that was stopped in the middle in Plex. */
final class StartedTitle {
    /** Zero for a film. */
    final int season;
    final int episode;
    final String episodeTitle;
    final long playedAt;
    final long positionMs;
    final long durationMs;
    private final boolean series;
    private final int tmdbId;

    private StartedTitle(JSONObject title) throws JSONException {
        series = "tv".equals(title.getString("mediaType"));
        tmdbId = title.getInt("tmdbId");
        season = title.optInt("seasonNumber");
        episode = title.optInt("episodeNumber");
        episodeTitle = title.isNull("episodeTitle") ? "" : title.getString("episodeTitle");
        playedAt = HomeRow.time(title.getString("lastPlayedAt"));
        positionMs = title.getLong("positionMs");
        durationMs = title.getLong("durationMs");
    }

    static List<StartedTitle> parse(String json) throws JSONException {
        JSONArray array = new JSONArray(json);
        List<StartedTitle> titles = new ArrayList<>();
        for (int index = 0; index < array.length(); index++) {
            titles.add(new StartedTitle(array.getJSONObject(index)));
        }
        return titles;
    }

    boolean isEpisode() {
        return series;
    }

    /** The same key as {@link Cleanup#key} of the title. */
    String key() {
        return (series ? "series:" : "movie:") + tmdbId;
    }
}
