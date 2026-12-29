package com.watchlist.tv;

import java.util.ArrayList;
import java.util.List;
import org.json.JSONException;
import org.json.JSONObject;

/** What is popular now on any service, the most popular first. */
final class Popular {
    static final Popular NONE = new Popular(List.of(), List.of());

    final List<WatchlistItem> movies;
    final List<WatchlistItem> series;

    private Popular(List<WatchlistItem> movies, List<WatchlistItem> series) {
        this.movies = movies;
        this.series = series;
    }

    static Popular parse(String json, String baseUrl) throws JSONException {
        JSONObject object = new JSONObject(json);
        return new Popular(
                WatchlistApiClient.parseItems(object.getJSONArray("movies").toString(), baseUrl),
                WatchlistApiClient.parseItems(object.getJSONArray("series").toString(), baseUrl));
    }

    List<WatchlistItem> all() {
        List<WatchlistItem> all = new ArrayList<>(movies);
        all.addAll(series);
        return all;
    }
}
