package com.watchlist.tv;

import java.util.ArrayList;
import java.util.List;
import org.json.JSONException;
import org.json.JSONObject;

/** What is popular this week on any service, the most popular first. */
final class Popular {
    static final Popular NONE = new Popular(List.of(), List.of(), List.of(), List.of());

    /** Rankings of the country. */
    final List<WatchlistItem> movies;
    final List<WatchlistItem> series;
    final List<WatchlistItem> worldMovies;
    final List<WatchlistItem> worldSeries;

    private Popular(
            List<WatchlistItem> movies,
            List<WatchlistItem> series,
            List<WatchlistItem> worldMovies,
            List<WatchlistItem> worldSeries) {
        this.movies = movies;
        this.series = series;
        this.worldMovies = worldMovies;
        this.worldSeries = worldSeries;
    }

    static Popular parse(String json, String baseUrl) throws JSONException {
        JSONObject object = new JSONObject(json);
        return new Popular(
                parse(object, "movies", baseUrl),
                parse(object, "series", baseUrl),
                parse(object, "worldMovies", baseUrl),
                parse(object, "worldSeries", baseUrl));
    }

    private static List<WatchlistItem> parse(JSONObject object, String name, String baseUrl) throws JSONException {
        return WatchlistApiClient.parseItems(object.getJSONArray(name).toString(), baseUrl);
    }

    List<WatchlistItem> all() {
        List<WatchlistItem> all = new ArrayList<>(movies);
        all.addAll(series);
        all.addAll(worldMovies);
        all.addAll(worldSeries);
        return all;
    }
}
