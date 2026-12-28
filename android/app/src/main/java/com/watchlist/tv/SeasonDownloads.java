package com.watchlist.tv;

import java.util.HashMap;
import java.util.Map;
import org.json.JSONArray;
import org.json.JSONException;
import org.json.JSONObject;

/** What Sonarr has of a series. Reading it changes nothing in Sonarr. */
final class SeasonDownloads {
    static final String READY = "ready";

    /** READY, or the backend's reason why Sonarr cannot be read. */
    final String status;
    /** Newest season that may be requested now: at most one ahead of the watched episodes. */
    int maxSeason;
    /** Estimated size of one episode, or zero when it is not known. */
    long episodeBytes;
    private final Map<Integer, Season> seasons = new HashMap<>();

    private SeasonDownloads(String status) {
        this.status = status;
    }

    /** The season in Sonarr, or null when Sonarr does not know it. */
    Season season(int number) {
        return seasons.get(number);
    }

    static SeasonDownloads parse(String json) throws JSONException {
        JSONObject object = new JSONObject(json);
        JSONArray array = object.optJSONArray("seasons");
        if (array == null) {
            return new SeasonDownloads(object.optString("status", "unavailable"));
        }
        SeasonDownloads downloads = new SeasonDownloads(READY);
        downloads.maxSeason = object.optInt("maxSeason");
        downloads.episodeBytes = object.optLong("estimatedEpisodeBytes");
        for (int index = 0; index < array.length(); index++) {
            JSONObject season = array.getJSONObject(index);
            downloads.seasons.put(season.getInt("seasonNumber"), new Season(
                    season.optInt("downloadedEpisodes"),
                    season.optInt("totalEpisodes"),
                    season.optBoolean("complete"),
                    season.optBoolean("monitored")));
        }
        return downloads;
    }

    /** Whether the season can be requested and was not yet. */
    boolean canOffer(int number) {
        Season season = season(number);
        return season != null && !season.complete && !season.monitored && number <= maxSeason;
    }

    /** Estimated size of the missing episodes in gigabytes, or zero when it is not known. */
    int missingGigabytes(int number, int airedEpisodes) {
        Season season = season(number);
        int missing = Math.max(0, airedEpisodes - (season == null ? 0 : season.downloadedEpisodes));
        return (int) Math.ceil(missing * episodeBytes / 1e9);
    }

    static final class Season {
        final int downloadedEpisodes;
        /** Zero until the series is in Sonarr. */
        final int totalEpisodes;
        final boolean complete;
        final boolean monitored;

        Season(int downloadedEpisodes, int totalEpisodes, boolean complete, boolean monitored) {
            this.downloadedEpisodes = downloadedEpisodes;
            this.totalEpisodes = totalEpisodes;
            this.complete = complete;
            this.monitored = monitored;
        }
    }
}
