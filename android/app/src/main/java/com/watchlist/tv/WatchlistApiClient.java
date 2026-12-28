package com.watchlist.tv;

import java.io.BufferedReader;
import java.io.IOException;
import java.io.InputStream;
import java.io.InputStreamReader;
import java.net.HttpURLConnection;
import java.net.URL;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.List;
import org.json.JSONArray;
import org.json.JSONException;
import org.json.JSONObject;

public final class WatchlistApiClient {
    private final String baseUrl;

    public WatchlistApiClient(String baseUrl) {
        this.baseUrl = trimTrailingSlash(baseUrl);
    }

    public List<WatchlistItem> getWatchlist(
            String collection,
            String sortMode,
            boolean includeUnavailable) throws IOException, JSONException {
        String json = get(buildWatchlistPath(collection, sortMode, includeUnavailable));
        return parseItems(json, baseUrl);
    }

    public WatchlistItemDetails getWatchlistItemDetails(String id) throws IOException, JSONException {
        String json = get(buildWatchlistDetailPath(id));
        return parseItemDetails(json, baseUrl);
    }

    public static String buildWatchlistPath(String mediaType, String sortMode, boolean includeUnavailable) {
        String collection = BrowsingState.MEDIA_TV.equals(mediaType)
                ? "tv"
                : BrowsingState.MEDIA_MOVIES.equals(mediaType) ? "movie" : "all";
        String sort = CollectionOrganizer.SORT_ALPHABETICAL.equals(sortMode)
                ? "title_asc"
                : "added_desc";
        String availability = "plex,not_on_plex,unreleased,unknown_match";
        return "/api/watchlist?collection=" + collection
                + "&availability=" + availability
                + "&sort=" + sort;
    }

    public static String buildAvailabilityRefreshPath() {
        return "/api/sync/availability/refresh";
    }

    public static String buildWatchlistDetailPath(String id) {
        return "/api/watchlist/" + id;
    }

    public SyncStatus getSyncStatus() throws IOException, JSONException {
        return parseSyncStatus(get("/api/sync/status"));
    }

    public AvailabilityRefreshResult refreshAvailability() throws IOException, JSONException {
        return parseAvailabilityRefreshResult(post(buildAvailabilityRefreshPath()));
    }

    public static List<WatchlistItem> parseItems(String json) throws JSONException {
        return parseItems(json, null);
    }

    private static List<WatchlistItem> parseItems(String json, String baseUrl) throws JSONException {
        JSONArray array = new JSONArray(json);
        List<WatchlistItem> items = new ArrayList<>();

        for (int index = 0; index < array.length(); index++) {
            JSONObject item = array.getJSONObject(index);
            items.add(new WatchlistItem(
                    item.getString("id"),
                    item.getString("mediaType"),
                    item.getString("source"),
                    item.getString("sourceId"),
                    item.getString("title"),
                    item.has("year") && !item.isNull("year") ? item.getInt("year") : null,
                    nullableString(item, "overview"),
                    resolveImageUrl(baseUrl, nullableString(item, "posterUrl")),
                    resolveImageUrl(baseUrl, nullableString(item, "backdropUrl")),
                    item.getString("releaseStatus"),
                    item.getString("availabilityStatus"),
                    item.optString("libraryMembership", WatchlistItem.MEMBERSHIP_WATCHLIST),
                    item.has("vodReleaseKnown") && !item.isNull("vodReleaseKnown")
                            && item.getBoolean("vodReleaseKnown"),
                    item.has("releasedOnVod") && !item.isNull("releasedOnVod")
                            && item.getBoolean("releasedOnVod"),
                    parseStringArray(item.optJSONArray("vodRegions")),
                    parseStringArray(item.optJSONArray("ownedServiceAvailability")),
                    item.getString("addedAt"),
                    item.getString("updatedAt")));
        }

        return items;
    }

    public static WatchlistItemDetails parseItemDetails(String json) throws JSONException {
        return parseItemDetails(json, null);
    }

    public static WatchlistItemDetails parseItemDetails(String json, String baseUrl) throws JSONException {
        JSONObject item = new JSONObject(json);
        return new WatchlistItemDetails(
                item.getString("id"),
                item.getString("mediaType"),
                item.getString("source"),
                item.getString("sourceId"),
                item.getString("title"),
                item.has("year") && !item.isNull("year") ? item.getInt("year") : null,
                nullableString(item, "overview"),
                resolveImageUrl(baseUrl, nullableString(item, "posterUrl")),
                resolveImageUrl(baseUrl, nullableString(item, "backdropUrl")),
                item.getString("releaseStatus"),
                item.getString("availabilityStatus"),
                item.optString("libraryMembership", WatchlistItem.MEMBERSHIP_WATCHLIST),
                item.has("vodReleaseKnown") && !item.isNull("vodReleaseKnown")
                        && item.getBoolean("vodReleaseKnown"),
                item.has("releasedOnVod") && !item.isNull("releasedOnVod")
                        && item.getBoolean("releasedOnVod"),
                parseStringArray(item.optJSONArray("vodRegions")),
                parseStringArray(item.optJSONArray("ownedServiceAvailability")),
                item.getString("addedAt"),
                item.getString("updatedAt"),
                parseStringArray(item.optJSONArray("genres")),
                item.has("runtimeMinutes") && !item.isNull("runtimeMinutes") ? item.getInt("runtimeMinutes") : null,
                nullableString(item, "originalLanguage"),
                item.has("tmdbVoteAverage") && !item.isNull("tmdbVoteAverage") ? item.getDouble("tmdbVoteAverage") : null,
                item.has("tmdbVoteCount") && !item.isNull("tmdbVoteCount") ? item.getInt("tmdbVoteCount") : null,
                item.optString("primaryActionLabel", "Unavailable"),
                item.has("primaryActionEnabled") && !item.isNull("primaryActionEnabled")
                        && item.getBoolean("primaryActionEnabled"),
                nullableString(item, "primaryActionTarget"),
                parseStreamingLinks(item.optJSONArray("streamingLinks")));
    }

    private static List<StreamingLink> parseStreamingLinks(JSONArray array) throws JSONException {
        List<StreamingLink> links = new ArrayList<>();
        if (array == null) {
            return links;
        }

        for (int index = 0; index < array.length(); index++) {
            JSONObject link = array.getJSONObject(index);
            links.add(new StreamingLink(
                    link.getString("providerName"),
                    link.getString("webUrl"),
                    nullableString(link, "androidUrl"),
                    nullableString(link, "androidTvUrl")));
        }

        return links;
    }

    private static List<String> parseStringArray(JSONArray array) throws JSONException {
        List<String> values = new ArrayList<>();
        if (array == null) {
            return values;
        }

        for (int index = 0; index < array.length(); index++) {
            values.add(array.getString(index));
        }

        return values;
    }

    static String resolveImageUrl(String baseUrl, String imageUrl) {
        if (imageUrl == null || imageUrl.isEmpty() || !imageUrl.startsWith("/")) {
            return imageUrl;
        }

        if (baseUrl == null || baseUrl.isEmpty()) {
            return imageUrl;
        }

        return trimTrailingSlash(baseUrl) + imageUrl;
    }

    public static SyncStatus parseSyncStatus(String json) throws JSONException {
        JSONObject object = new JSONObject(json);
        return new SyncStatus(
                object.getString("status"),
                object.getString("lastSuccessfulSyncAt"));
    }

    public static AvailabilityRefreshResult parseAvailabilityRefreshResult(String json) throws JSONException {
        JSONObject object = new JSONObject(json);
        return new AvailabilityRefreshResult(
                object.getString("status"),
                object.getBoolean("ranPlexSync"),
                object.getString("reason"));
    }

    private static String nullableString(JSONObject object, String name) throws JSONException {
        return object.has(name) && !object.isNull(name) ? object.getString(name) : null;
    }

    private String get(String path) throws IOException {
        URL url = new URL(baseUrl + path);
        HttpURLConnection connection = (HttpURLConnection) url.openConnection();
        connection.setConnectTimeout(5000);
        connection.setReadTimeout(5000);
        connection.setRequestMethod("GET");

        int statusCode = connection.getResponseCode();
        InputStream stream = statusCode >= 200 && statusCode < 300
                ? connection.getInputStream()
                : connection.getErrorStream();
        String body = readAll(stream);
        connection.disconnect();

        if (statusCode < 200 || statusCode >= 300) {
            throw new IOException("Backend returned HTTP " + statusCode + ": " + body);
        }

        return body;
    }

    private String post(String path) throws IOException {
        URL url = new URL(baseUrl + path);
        HttpURLConnection connection = (HttpURLConnection) url.openConnection();
        connection.setConnectTimeout(5000);
        connection.setReadTimeout(30000);
        connection.setRequestMethod("POST");
        connection.setDoOutput(true);
        connection.setFixedLengthStreamingMode(0);

        int statusCode = connection.getResponseCode();
        InputStream stream = statusCode >= 200 && statusCode < 300
                ? connection.getInputStream()
                : connection.getErrorStream();
        String body = readAll(stream);
        connection.disconnect();

        if (statusCode < 200 || statusCode >= 300) {
            throw new IOException("Backend returned HTTP " + statusCode + ": " + body);
        }

        return body;
    }

    private static String readAll(InputStream stream) throws IOException {
        if (stream == null) {
            return "";
        }

        StringBuilder builder = new StringBuilder();
        try (BufferedReader reader = new BufferedReader(new InputStreamReader(stream, StandardCharsets.UTF_8))) {
            String line;
            while ((line = reader.readLine()) != null) {
                builder.append(line);
            }
        }

        return builder.toString();
    }

    private static String trimTrailingSlash(String value) {
        if (value.endsWith("/")) {
            return value.substring(0, value.length() - 1);
        }

        return value;
    }
}
