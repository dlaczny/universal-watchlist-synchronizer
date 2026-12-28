package com.watchlist.tv;

import java.util.ArrayList;
import java.util.List;
import org.json.JSONArray;
import org.json.JSONException;
import org.json.JSONObject;

/** What the backend did with episodes that were marked as watched, or taken back. */
final class WatchedChange {
    static final String SAVED = "saved";
    static final String NOTHING_TO_CHANGE = "nothing_to_change";

    final String status;
    /** Episodes that changed. The same list takes the change back. */
    final List<SeriesInfo.Episode> episodes;

    WatchedChange(String status, List<SeriesInfo.Episode> episodes) {
        this.status = status;
        this.episodes = episodes;
    }

    boolean isSaved() {
        return SAVED.equals(status);
    }

    int message() {
        if (isSaved()) {
            return R.string.watched_saved;
        }
        return NOTHING_TO_CHANGE.equals(status)
                ? R.string.watched_nothing
                : "not_connected".equals(status) ? R.string.watched_not_connected : R.string.watched_failed;
    }

    static JSONObject request(int tmdbId, List<SeriesInfo.Episode> episodes) throws JSONException {
        JSONArray numbers = new JSONArray();
        for (SeriesInfo.Episode episode : episodes) {
            numbers.put(new JSONObject().put("seasonNumber", episode.season).put("number", episode.number));
        }
        return new JSONObject().put("tmdbId", tmdbId).put("episodes", numbers);
    }

    static WatchedChange parse(String json) throws JSONException {
        JSONObject object = new JSONObject(json);
        List<SeriesInfo.Episode> episodes = new ArrayList<>();
        JSONArray array = object.optJSONArray("episodes");
        for (int index = 0; array != null && index < array.length(); index++) {
            JSONObject episode = array.getJSONObject(index);
            episodes.add(new SeriesInfo.Episode(
                    episode.getInt("seasonNumber"), episode.getInt("number"), "", "", true));
        }
        return new WatchedChange(object.optString("status", "unavailable"), episodes);
    }
}
